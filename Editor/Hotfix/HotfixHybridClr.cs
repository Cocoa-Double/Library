using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// "HybridCLR 빌드 준비(Generate All)" 임시 빌드의 기록입니다(Library/CocoaHotfix/hybridclr-bridge-slots.json). 출시 빌드는 지문이 같아야 통과합니다.
    /// </summary>
    [Serializable]
    public sealed class HotfixBridgeRecord
    {
        public const string FileName = "hybridclr-bridge-slots.json";

        /// <summary>빌드 대상(BuildTarget 이름).</summary>
        public string target;

        /// <summary>기록한 시각(UTC, PatchVersion 형식).</summary>
        public string recordedAt;

        /// <summary>임시 빌드가 시작만 하고 아직 끝나지 않았는지(빌드 전 단계에서 true 로 쓰고, 주입 단계에서 false 로 씀).</summary>
        public bool inProgress;

        /// <summary>임시 빌드에서 주입했는지. 꺼져 있었거나 대상이 없었으면 false(그 빌드의 슬롯 브리지는 없음).</summary>
        public bool injected;

        /// <summary>임시 빌드의 플레이어 지문(Unity 버전·백엔드·플랫폼·Development·HybridCLR·모든 스크립트 DLL MVID). 출시 빌드의 지문과 같아야 합니다.</summary>
        public string fingerprint;

        /// <summary>Generate/All 이 끝난 뒤의 MethodBridge.inc SHA-256(우리 메뉴로 실행했을 때만). 있으면 출시 빌드 때 같은지 봅니다(다른 대상으로 MethodBridge 만 다시 만든 경우).</summary>
        public string methodBridgeSha256;

        /// <summary>슬롯 델리게이트 Invoke 시그니처("반환(인자,…)", 정렬). 진단용입니다(지문이 다를 때 차이를 보여 줌).</summary>
        public List<string> signatures = new List<string>();
    }

    /// <summary>
    /// IL2CPP 코드 핫픽스(HybridCLR) 연동 지점입니다. HybridCLR 패키지 API 를 쓰는 선택 어셈블리(CocoaLib.Hotfix.Editor.HybridCLR)가 에디터 로드 때 콜백을 채우고,
    /// 빌드 훅·패치 빌더(CocoaLib.Hotfix.Editor.Cecil)와 설정 화면은 이 콜백만 봅니다. 그래서 HybridCLR 가 없어도 이 어셈블리는 컴파일됩니다.
    /// </summary>
    /// <remarks>
    /// <para><b>브리지 함수</b>: IL2CPP 코드(주입된 분기)가 패치(인터프리터) 메서드를 델리게이트로 부르려면 HybridCLR 의 Native2Managed 브리지가 필요합니다.
    /// HybridCLR 는 "Generate/All" 때 잘라낸 AOT DLL 의 모든 델리게이트 Invoke 로 브리지(MethodBridge.inc)를 만듭니다. 그 임시 빌드에도 주입이 돌아 슬롯 델리게이트가 들어가므로
    /// 따로 힌트를 둘 필요는 없지만, Generate/All 뒤에 코드나 설정이 바뀌면(슬롯 시그니처, 구조체 레이아웃, 통로, AOT 코드) 브리지가 지금 빌드와 맞지 않아
    /// 패치 적용 뒤 ExecutionEngineException(NotSupportNative2Managed) 같은 실행 중 오류가 날 수 있습니다. 그래서 임시 빌드의 플레이어 지문(모든 스크립트 DLL 의 MVID 포함)을
    /// 기록해 두고, 출시 빌드의 지문이 <b>같아야</b> 통과시킵니다(<see cref="CheckBridge"/>). MVID 비교는 Unity 의 결정적 컴파일(Player Settings 의 Use Deterministic Compilation, 기본 켬)을
    /// 전제로 하므로 꺼져 있으면 경고합니다. MethodBridge.inc 가 기록 뒤에 만들어졌고 브리지 함수(__N2M_)가 들어 있는지도 봅니다.</para>
    /// </remarks>
    public static class HotfixHybridClr
    {
        #region Constants

        /// <summary>HybridCLR "Generate/All" 이 잘라낸 AOT DLL 을 얻으려고 하는 임시 플레이어 빌드의 출력 폴더(StripAOTDllCommand, 프로젝트 기준).</summary>
        public const string TempBuildFolder = "Temp/HybridCLR/StrippedAOTDllsTempProj";

        #endregion

        #region Hooks

        /// <summary>HybridCLR 설정의 enable 값. 없으면(패키지 없음) null.</summary>
        public static Func<bool> IsEnabled;

        /// <summary>HybridCLR Installer 로 libil2cpp 를 설치했고 패키지 버전과 같은지. 없으면 null.</summary>
        public static Func<bool> IsInstalled;

        /// <summary>빌드 대상별로 잘라낸 AOT DLL 폴더(SettingsUtil.GetAssembliesPostIl2CppStripDir). 없으면 null.</summary>
        public static Func<BuildTarget, string> StrippedAotDirectory;

        /// <summary>MethodBridge.inc 경로({SettingsUtil.GeneratedCppDir}/MethodBridge.inc). 없으면 null.</summary>
        public static Func<string> MethodBridgePath;

        /// <summary>AOT DLL 에서 제네릭이 아닌 메서드 본문과 리소스를 지워 보충 메타데이터 크기를 줄입니다(AOTAssemblyMetadataStripper.Strip). 없으면 null.</summary>
        public static Func<byte[], byte[]> StripMetadata;

        /// <summary>형식 전달(netstandard → mscorlib 등)을 따라갈 facade DLL 이 있는 폴더(HybridCLR 패키지의 Data~/NetStandard). 없으면 null.</summary>
        public static Func<string[]> FacadeDirectories;

        #endregion

        #region Static Fields

        private static string _status;
        private static MessageType _statusType;
        private static DateTime _statusAt;

        #endregion

        #region Properties

        /// <summary>HybridCLR 패키지가 있는지(정의 기호 COCOALIB_HYBRIDCLR — versionDefines 로 켜짐).</summary>
        public static bool IsPackageInstalled
        {
            get
            {
#if COCOALIB_HYBRIDCLR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>HybridCLR 가 켜져 있어 IL2CPP 빌드에서 패치를 실행할 수 있는지(패키지 있음 + 설정 enable).</summary>
        public static bool IsActive
        {
            get
            {
                Func<bool> enabled = IsEnabled;
                try
                {
                    return enabled != null && enabled();
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>브리지 기록 경로.</summary>
        public static string BridgeRecordPath
        {
            get { return HotfixSettings.ProjectPath(Path.Combine("Library", "CocoaHotfix", HotfixBridgeRecord.FileName)); }
        }

        #endregion

        #region Public API

        /// <summary>빌드 출력 경로가 HybridCLR Generate/All 의 임시 빌드인지.</summary>
        public static bool IsGenerateTempBuild(string outputPath)
        {
            return !string.IsNullOrEmpty(outputPath) && outputPath.Replace('\\', '/').IndexOf(TempBuildFolder, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>임시 빌드의 기록을 씁니다(지문, 주입 여부, 진단용 슬롯 시그니처). inProgress 면 시작 표시만.</summary>
        public static void WriteBridgeRecord(string path, string target, string fingerprint, bool injected, bool inProgress, IEnumerable<string> signatures, DateTime utcNow)
        {
            HotfixBridgeRecord record = new HotfixBridgeRecord
            {
                target = target, fingerprint = fingerprint ?? string.Empty, injected = injected, inProgress = inProgress, recordedAt = PatchVersion.FormatUtc(utcNow)
            };
            if (signatures != null)
            {
                record.signatures.AddRange(new SortedSet<string>(signatures, StringComparer.Ordinal));
            }

            WriteRecord(path, record);
        }

        /// <summary>기록을 그대로 씁니다.</summary>
        public static void WriteRecord(string path, HotfixBridgeRecord record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(record, true), AtomicFile.Utf8NoBom);
        }

        /// <summary>브리지 기록을 읽습니다. 없거나 깨졌으면 null.</summary>
        public static HotfixBridgeRecord ReadBridgeRecord(string path)
        {
            try
            {
                return File.Exists(path) ? JsonUtility.FromJson<HotfixBridgeRecord>(File.ReadAllText(path)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 출시 빌드를 브리지 기록과 대조합니다. 문제 목록(비면 통과): 기록 없음·진행 중, 다른 빌드 대상, 임시 빌드에서 주입 없음, 지문이 다름(슬롯 시그니처 차이를 진단으로 덧붙임),
        /// MethodBridge.inc 없음·기록보다 옛것·브리지 함수(__N2M_) 없음·Generate/All 직후와 내용이 다름.
        /// </summary>
        public static List<string> CheckBridge(HotfixBridgeRecord record, string target, string fingerprint, IEnumerable<string> signatures, string methodBridgePath)
        {
            List<string> problems = new List<string>();
            if (record == null)
            {
                problems.Add("HybridCLR 빌드 준비(Generate All) 기록이 없습니다");
                return problems;
            }

            if (record.inProgress)
            {
                problems.Add("마지막 Generate/All 의 임시 빌드가 끝나지 않았습니다(실패했거나 중단됨)");
                return problems;
            }

            if (!string.Equals(record.target, target, StringComparison.Ordinal))
            {
                problems.Add($"마지막 Generate/All 은 {record.target} 대상이었습니다(지금 {target})");
            }

            if (!record.injected)
            {
                problems.Add("마지막 Generate/All 의 임시 빌드에서는 주입하지 않았습니다(핫픽스 주입이 꺼져 있었거나 대상이 없었음)");
            }
            else if (!string.Equals(record.fingerprint, fingerprint, StringComparison.Ordinal))
            {
                string detail = DescribeSignatureDifference(record.signatures, signatures);
                problems.Add("Generate/All 이후 코드·설정이 바뀌었습니다(플레이어 지문이 다름 — 스크립트 DLL, Development 여부, Unity 버전 등)" + (detail != null ? ". " + detail : string.Empty));
            }

            if (string.IsNullOrEmpty(methodBridgePath) || !File.Exists(methodBridgePath))
            {
                problems.Add($"MethodBridge.inc 가 없습니다({methodBridgePath})");
                return problems;
            }

            if (PatchVersion.TryParseUtc(record.recordedAt, out DateTime recordedAt) && File.GetLastWriteTimeUtc(methodBridgePath) < recordedAt)
            {
                problems.Add("MethodBridge.inc 가 기록보다 옛것입니다(Generate/All 이 끝까지 돌지 않음)");
            }

            string text = File.ReadAllText(methodBridgePath);
            if (text.IndexOf("__N2M_", StringComparison.Ordinal) < 0)
            {
                problems.Add("MethodBridge.inc 에 브리지 함수(__N2M_)가 없습니다(빈 파일 — Generate/All 이 끝까지 돌지 않음)");
            }

            if (!string.IsNullOrEmpty(record.methodBridgeSha256) && !HashUtil.HexEquals(record.methodBridgeSha256, HashUtil.Sha256Hex(Encoding.UTF8.GetBytes(text))))
            {
                problems.Add("MethodBridge.inc 가 Generate/All 직후와 다릅니다(다른 대상으로 MethodBridge 를 다시 만들었을 수 있음)");
            }

            return problems;
        }

        /// <summary>
        /// 우리 메뉴로 Generate/All 을 마친 뒤 부릅니다. 기록이 started 이후에 쓰였고 끝났으며 주입했는지 확인하고, 맞으면 MethodBridge.inc 의 SHA-256 을 기록에 적습니다.
        /// 성공이면 true. 메시지는 사람이 읽을 결과입니다.
        /// </summary>
        public static bool FinishGenerate(DateTime started, string recordPath, string methodBridgePath, out string message)
        {
            HotfixBridgeRecord record = ReadBridgeRecord(recordPath);
            DateTime startedSecond = new DateTime(started.Ticks - started.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            if (record == null || !PatchVersion.TryParseUtc(record.recordedAt, out DateTime recordedAt) || recordedAt < startedSecond)
            {
                message = "Generate/All 은 끝났지만 이번 임시 빌드의 기록이 없습니다. 핫픽스 주입이 켜져 있는지, 임시 빌드가 실패하지 않았는지 콘솔을 확인하세요.";
                return false;
            }

            if (record.inProgress)
            {
                message = "Generate/All 의 임시 빌드가 끝나지 않았습니다(실패). 콘솔의 빌드 오류를 확인한 뒤 다시 실행하세요.";
                return false;
            }

            if (!record.injected)
            {
                message = "Generate/All 의 임시 빌드에서 주입하지 않았습니다(핫픽스 주입 꺼짐 또는 대상 없음). 이 상태로 출시 빌드를 하면 브리지 검사가 멈춥니다.";
                return false;
            }

            if (string.IsNullOrEmpty(methodBridgePath) || !File.Exists(methodBridgePath))
            {
                message = $"MethodBridge.inc 가 없습니다({methodBridgePath}). Generate/All 이 끝까지 돌지 않았습니다.";
                return false;
            }

            record.methodBridgeSha256 = HashUtil.Sha256Hex(Encoding.UTF8.GetBytes(File.ReadAllText(methodBridgePath)));
            WriteRecord(recordPath, record);
            message = $"HybridCLR 빌드 준비(Generate All)를 마쳤습니다({record.target}, 슬롯 시그니처 {record.signatures.Count} 개). 코드·설정을 바꾸지 말고 바로 출시 빌드를 하세요.";
            return true;
        }

        /// <summary>
        /// Unity 결정적 컴파일(Player Settings 의 Use Deterministic Compilation)이 켜져 있는지. 알 수 없으면 null.
        /// 공개 API 가 없어(UnityCsReference 의 PlayerSettings.UseDeterministicCompilation 은 internal) 리플렉션으로 읽고, 실패하면 ProjectSettings.asset 의 useDeterministicCompilation 값을 봅니다.
        /// </summary>
        public static bool? IsDeterministicCompilation()
        {
            try
            {
                System.Reflection.PropertyInfo property = typeof(PlayerSettings).GetProperty("UseDeterministicCompilation",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (property != null && property.PropertyType == typeof(bool))
                {
                    return (bool)property.GetValue(null, null);
                }
            }
            catch (Exception)
            {
                //== 아래 파일로 봅니다.
            }

            try
            {
                string asset = HotfixSettings.ProjectPath(Path.Combine("ProjectSettings", "ProjectSettings.asset"));
                if (File.Exists(asset))
                {
                    System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(asset), @"useDeterministicCompilation:\s*(\d)");
                    if (match.Success)
                    {
                        return match.Groups[1].Value != "0";
                    }
                }
            }
            catch (Exception)
            {
                //== 알 수 없음.
            }

            return null;
        }

        /// <summary>설정 화면용 상태 문장. HybridCLR 가 없으면 null. 설치 확인이 파일을 읽으므로 2 초 동안 결과를 재사용합니다(OnGUI 는 프레임마다 여러 번 불림).</summary>
        public static string DescribeStatus(out MessageType type)
        {
            DateTime now = DateTime.UtcNow;
            if (_statusAt != default(DateTime) && (now - _statusAt).TotalSeconds < 2d)
            {
                type = _statusType;
                return _status;
            }

            _status = BuildStatus(out _statusType);
            _statusAt = now;
            type = _statusType;
            return _status;
        }

        #endregion

        #region Private Helpers

        //== 지문이 다를 때 진단용으로 슬롯 시그니처 차이(새로 생긴 것)를 몇 개 보여 줍니다. 같으면 null.
        private static string DescribeSignatureDifference(List<string> recorded, IEnumerable<string> current)
        {
            if (current == null)
            {
                return null;
            }

            HashSet<string> known = new HashSet<string>(recorded ?? new List<string>(), StringComparer.Ordinal);
            List<string> added = new List<string>();
            foreach (string signature in current)
            {
                if (!known.Contains(signature) && !added.Contains(signature))
                {
                    added.Add(signature);
                }
            }

            if (added.Count == 0)
            {
                return null;
            }

            added.Sort(StringComparer.Ordinal);
            return $"Generate/All 뒤에 생긴 슬롯 시그니처 {added.Count} 개: {string.Join(", ", added.GetRange(0, Math.Min(5, added.Count)))}{(added.Count > 5 ? " …" : string.Empty)}";
        }

        private static string BuildStatus(out MessageType type)
        {
            type = MessageType.Info;
            if (!IsPackageInstalled)
            {
                return null;
            }

            Func<bool> installed = IsInstalled;
            bool libil2cpp;
            try
            {
                libil2cpp = installed != null && installed();
            }
            catch (Exception)
            {
                libil2cpp = false;
            }

            if (!libil2cpp)
            {
                type = MessageType.Warning;
                return "HybridCLR 패키지는 있지만 libil2cpp 가 설치되지 않았거나 패키지와 버전이 다릅니다. 메뉴 HybridCLR/Installer... 에서 Install 을 누르세요.";
            }

            if (!IsActive)
            {
                type = MessageType.Warning;
                return "HybridCLR 설정(enable)이 꺼져 있어 IL2CPP 빌드에 주입하지 않습니다.";
            }

            HotfixBridgeRecord record = ReadBridgeRecord(BridgeRecordPath);
            if (record == null)
            {
                type = MessageType.Warning;
                return "IL2CPP + HybridCLR 로 패치를 실행합니다. 출시 빌드 전에 Cocoa/Lib/Hotfix/HybridCLR 빌드 준비 (Generate All) 를 실행하세요(아직 기록 없음).";
            }

            if (IsDeterministicCompilation() == false)
            {
                type = MessageType.Warning;
                return "Player Settings 의 Use Deterministic Compilation 이 꺼져 있습니다. 브리지 검사는 Generate/All 과 출시 빌드의 스크립트 DLL MVID 가 같다는 전제라 켜 두세요.";
            }

            return $"IL2CPP + HybridCLR 로 패치를 실행합니다. 마지막 빌드 준비: {record.recordedAt}, {record.target}{(record.inProgress ? "(끝나지 않음)" : string.Empty)}. "
                   + "출시 빌드 직전에 항상 다시 실행하세요(그 뒤 코드·설정이 바뀌면 빌드가 멈춥니다).";
        }

        #endregion
    }
}
