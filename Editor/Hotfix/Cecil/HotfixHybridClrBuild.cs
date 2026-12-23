using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// IL2CPP + HybridCLR 빌드에서 주입 단계가 하는 일: 슬롯 델리게이트 시그니처 모으기, "Generate/All" 임시 빌드의 브리지 기록, 출시 빌드의 브리지 검사.
    /// </summary>
    /// <remarks>
    /// 통과 조건은 Generate/All 임시 빌드와 출시 빌드의 플레이어 지문이 같은 것입니다(<see cref="HotfixHybridClr.CheckBridge"/>). 슬롯 시그니처(슬롯 필드 타입의 Invoke 를
    /// "반환(인자,…)" 로 적은 것, Sig_N 번호는 쓰지 않음)는 진단용으로 기록해 지문이 다를 때 무엇이 새로 생겼는지 보여 줍니다.
    /// </remarks>
    public static class HotfixHybridClrBuild
    {
        #region Public API

        /// <summary>주입된 어셈블리의 슬롯 델리게이트 Invoke 시그니처를 모읍니다(주입되지 않은 어셈블리면 아무것도 더하지 않음).</summary>
        public static void CollectSlotSignatures(ModuleDefinition module, ISet<string> into)
        {
            TypeDefinition slots = module.GetType(HotfixNames.SlotsType);
            if (slots == null)
            {
                return;
            }

            for (int i = 0; i < slots.Fields.Count; i++)
            {
                FieldDefinition field = slots.Fields[i];
                if (!field.IsStatic || field.IsLiteral)
                {
                    continue;
                }

                string signature = DescribeInvoke(field.FieldType);
                if (signature != null)
                {
                    into.Add(signature);
                }
            }
        }

        /// <summary>DLL 파일들의 슬롯 시그니처(정렬).</summary>
        public static SortedSet<string> CollectSlotSignatures(IEnumerable<string> dllPaths)
        {
            SortedSet<string> signatures = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string path in dllPaths)
            {
                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
                {
                    CollectSlotSignatures(module, signatures);
                }
            }

            return signatures;
        }

        /// <summary>델리게이트 타입의 Invoke 를 "반환(인자,…)" 로. 델리게이트가 아니면 null.</summary>
        public static string DescribeInvoke(TypeReference delegateType)
        {
            if (delegateType is GenericInstanceType instance)
            {
                string name = instance.ElementType.FullName;
                bool func = name.StartsWith("System.Func`", StringComparison.Ordinal);
                bool action = name.StartsWith("System.Action`", StringComparison.Ordinal);
                if (!func && !action)
                {
                    return null;
                }

                List<string> parameters = new List<string>();
                int count = instance.GenericArguments.Count - (func ? 1 : 0);
                for (int i = 0; i < count; i++)
                {
                    parameters.Add(HotfixPatchRewriter.SignatureName(instance.GenericArguments[i]));
                }

                string returnType = func ? HotfixPatchRewriter.SignatureName(instance.GenericArguments[instance.GenericArguments.Count - 1]) : "System.Void";
                return returnType + "(" + string.Join(",", parameters) + ")";
            }

            if (delegateType.FullName == "System.Action")
            {
                return "System.Void()";
            }

            TypeDefinition definition = delegateType as TypeDefinition;
            if (definition == null)
            {
                return null;
            }

            for (int i = 0; i < definition.Methods.Count; i++)
            {
                MethodDefinition invoke = definition.Methods[i];
                if (invoke.Name != "Invoke")
                {
                    continue;
                }

                List<string> parameters = new List<string>();
                for (int p = 0; p < invoke.Parameters.Count; p++)
                {
                    parameters.Add(HotfixPatchRewriter.SignatureName(invoke.Parameters[p].ParameterType));
                }

                return HotfixPatchRewriter.SignatureName(invoke.ReturnType) + "(" + string.Join(",", parameters) + ")";
            }

            return null;
        }

        /// <summary>
        /// IL2CPP + HybridCLR 빌드의 주입 직후 단계. Generate/All 임시 빌드면 기록(지문, 진단용 슬롯 시그니처)을 쓰고 true(기준 빌드로 보관하지 않음),
        /// 출시 빌드면 기록과 지문을 대조하고 false. 대조가 실패하면 설정에 따라 BuildFailedException 또는 경고.
        /// </summary>
        public static bool AfterInjection(BuildReport report, string fingerprint, IList<string> injectedDlls, bool failOnMismatch)
        {
            Func<string> bridgePath = HotfixHybridClr.MethodBridgePath;
            return AfterInjection(report.summary.platform.ToString(), report.summary.outputPath, fingerprint, injectedDlls, failOnMismatch, HotfixHybridClr.BridgeRecordPath,
                bridgePath != null ? bridgePath() : null);
        }

        /// <summary>빌드 대상·출력 경로·지문과 기록·MethodBridge.inc 경로를 직접 받는 판(테스트·도구용).</summary>
        public static bool AfterInjection(string target, string outputPath, string fingerprint, IList<string> injectedDlls, bool failOnMismatch, string recordPath, string methodBridgePath)
        {
            SortedSet<string> signatures = CollectSlotSignatures(injectedDlls);
            if (HotfixHybridClr.IsGenerateTempBuild(outputPath))
            {
                HotfixHybridClr.WriteBridgeRecord(recordPath, target, fingerprint, true, false, signatures, DateTime.UtcNow);
                Debug.Log($"[Hotfix] HybridCLR 빌드 준비: 이 빌드의 지문과 슬롯 시그니처 {signatures.Count} 개를 기록했습니다({recordPath}). 이 임시 빌드는 기준 빌드로 보관하지 않습니다.");
                return true;
            }

            if (HotfixHybridClr.IsDeterministicCompilation() == false)
            {
                Debug.LogWarning("[Hotfix] Player Settings 의 Use Deterministic Compilation 이 꺼져 있어, 코드가 같아도 스크립트 DLL 의 MVID 가 빌드마다 달라 브리지 검사가 늘 실패할 수 있습니다. 켜 두세요.");
            }

            List<string> problems = HotfixHybridClr.CheckBridge(HotfixHybridClr.ReadBridgeRecord(recordPath), target, fingerprint, signatures, methodBridgePath);
            if (problems.Count > 0)
            {
                string message = "[Hotfix] IL2CPP 브리지 함수가 지금 빌드와 맞지 않을 수 있습니다(패치 적용 뒤 ExecutionEngineException 등). "
                                 + "출시 빌드 직전에 Cocoa/Lib/Hotfix/HybridCLR 빌드 준비 (Generate All) 를 실행한 뒤 다시 빌드하세요.\n- " + string.Join("\n- ", problems);
                if (failOnMismatch)
                {
                    throw new BuildFailedException(message);
                }

                Debug.LogWarning(message + "\n(설정 '브리지 검사' 가 꺼져 있어 빌드를 계속합니다.)");
            }

            return false;
        }

        /// <summary>Generate/All 임시 빌드가 시작될 때(빌드 전 단계) "진행 중" 기록을 씁니다. 임시 빌드가 아니면 아무것도 하지 않고 false.</summary>
        public static bool MarkTempBuildStarted(string target, string outputPath, string recordPath)
        {
            if (!HotfixHybridClr.IsGenerateTempBuild(outputPath))
            {
                return false;
            }

            HotfixHybridClr.WriteBridgeRecord(recordPath, target, null, false, true, null, DateTime.UtcNow);
            return true;
        }

        /// <summary>Generate/All 임시 빌드에서 주입하지 않고 끝날 때(주입 꺼짐, 대상 없음 등) "주입 없음" 기록을 씁니다. 임시 빌드가 아니면 false.</summary>
        public static bool RecordTempBuildWithoutInjection(string target, string outputPath, string fingerprint, string recordPath)
        {
            if (!HotfixHybridClr.IsGenerateTempBuild(outputPath))
            {
                return false;
            }

            HotfixHybridClr.WriteBridgeRecord(recordPath, target, fingerprint, false, false, null, DateTime.UtcNow);
            return true;
        }

        #endregion
    }

    /// <summary>
    /// IL2CPP + HybridCLR 출시 빌드가 끝나면 HybridCLR 가 모아 둔 잘라낸 AOT DLL(AssembliesPostIl2CppStrip/{대상})을 그 기준 빌드에 보관합니다(<see cref="HotfixAotMetadata"/>).
    /// </summary>
    /// <remarks>
    /// HybridCLR 의 CopyStrippedAOTAssemblies(빌드 후 순서 0)가 이번 빌드의 잘라낸 DLL 을 그 폴더로 복사한 뒤에 돌도록 순서를 100 으로 둡니다. 이번 빌드에서 주입·보관한 기준 빌드가 있을 때만
    /// 보관하므로 다른 빌드의 DLL 이 섞이지 않습니다. 보관하지 못하면 오류 로그를 남기며, 그 빌드용 패치는 AOT 에 없는 제네릭을 쓰면 만들 수 없습니다(패치 빌더가 알림).
    /// </remarks>
    public sealed class HotfixAotMetadataArchiver : IPostprocessBuildWithReport
    {
        public int callbackOrder
        {
            get { return 100; }
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            string folder = HotfixBuildHook.TakeArchivedFolder();
            if (folder == null)
            {
                return;
            }

            Func<BuildTarget, string> directory = HotfixHybridClr.StrippedAotDirectory;
            string stripped = directory != null ? directory(report.summary.platform) : null;
            if (string.IsNullOrEmpty(stripped) || !Directory.Exists(stripped))
            {
                Debug.LogError($"[Hotfix] 잘라낸 AOT DLL 폴더를 찾지 못해 보충 메타데이터를 보관하지 못했습니다({stripped}). 이 빌드용 패치는 AOT 에 없는 제네릭 조합을 쓸 수 없습니다.");
                return;
            }

            try
            {
                HotfixAotMetadataIndex index = HotfixAotMetadata.Archive(folder, stripped, report.summary.platform.ToString());
                Debug.Log($"[Hotfix] 보충 메타데이터용 AOT DLL {index.files.Count} 개를 기준 빌드에 보관했습니다: {Path.Combine(folder, HotfixAotMetadataIndex.FileName)}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[Hotfix] 보충 메타데이터를 보관하지 못했습니다: {e}");
            }
        }
    }
}
