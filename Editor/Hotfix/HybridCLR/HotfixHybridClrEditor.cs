using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

using HybridCLR;
using HybridCLR.CodeGen.AOT;
using HybridCLR.Commands;
using HybridCLR.Installer;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// HybridCLR 패키지(com.code-philosophy.hybridclr 10.0.0)의 에디터 API 를 핫픽스 빌드 훅·패치 빌더에 이어 주는 선택 어셈블리입니다(정의 기호 COCOALIB_HYBRIDCLR).
    /// </summary>
    /// <remarks>
    /// <para>에디터 로드 때 <see cref="HotfixHybridClr"/> 의 콜백을 채웁니다: 설정 enable(SettingsUtil.Enable), libil2cpp 설치 여부(InstallerController), 잘라낸 AOT DLL 폴더
    /// (SettingsUtil.GetAssembliesPostIl2CppStripDir — Library/HybridCLR/AssembliesPostIl2CppStrip/{대상}), MethodBridge.inc 경로(SettingsUtil.GeneratedCppDir), 메타데이터 줄이기
    /// (AOTAssemblyMetadataStripper.Strip). 다른 핫픽스 어셈블리는 HybridCLR 를 직접 참조하지 않습니다.</para>
    /// <para>메뉴 "HybridCLR 빌드 준비 (Generate All)" 는 HybridCLR 의 PrebuildCommand.GenerateAll 을 부릅니다. 이 명령은 잘라낸 AOT DLL 을 얻으려고 임시 플레이어 빌드를 하는데,
    /// 그 빌드에도 주입이 돌아 슬롯 델리게이트의 브리지 함수가 만들어집니다. [Hotfixable] 이나 그 시그니처를 바꿨으면 출시 빌드 전에 다시 실행하세요.</para>
    /// </remarks>
    [InitializeOnLoad]
    public static class HotfixHybridClrEditor
    {
        #region Constants

        //== 메뉴 경로에서 '/' 는 하위 메뉴를 만들므로 이름에는 쓰지 않습니다("Generate/All" 로 쓰면 "…(Generate" > "All)" 로 쪼개짐).
        private const string GenerateMenu = HotfixSettings.MenuRoot + "HybridCLR 빌드 준비 (Generate All)";

        #endregion

        #region Constructors

        static HotfixHybridClrEditor()
        {
            HotfixHybridClr.IsEnabled = () => SettingsUtil.Enable;
            HotfixHybridClr.IsInstalled = IsLibil2cppInstalled;
            HotfixHybridClr.StrippedAotDirectory = target => SettingsUtil.GetAssembliesPostIl2CppStripDir(target);
            HotfixHybridClr.MethodBridgePath = () => SettingsUtil.GeneratedCppDir + "/MethodBridge.inc";
            HotfixHybridClr.StripMetadata = AOTAssemblyMetadataStripper.Strip;
            //== HybridCLR 도 형식 전달을 따라갈 때 이 netstandard facade 를 씁니다(AssemblyCacheBase.LoadNetStandard, MetaUtil.ResolveNetStandardAssemblyPath).
            HotfixHybridClr.FacadeDirectories = () => new[] { $"{SettingsUtil.ProjectDir}/{SettingsUtil.HybridCLRDataPathInPackage}/NetStandard" };
        }

        #endregion

        #region Menu Items

        [MenuItem(GenerateMenu, false, 302)]
        private static void GenerateAll()
        {
            if (!IsIl2cppTarget())
            {
                EditorUtility.DisplayDialog("HybridCLR 빌드 준비", "지금 빌드 대상의 스크립팅 백엔드가 IL2CPP 가 아닙니다. Player Settings 에서 IL2CPP 로 바꾼 뒤 실행하세요.", "확인");
                return;
            }

            if (!IsLibil2cppInstalled())
            {
                EditorUtility.DisplayDialog("HybridCLR 빌드 준비", "HybridCLR 의 libil2cpp 가 설치되지 않았거나 패키지와 버전이 다릅니다. HybridCLR/Installer... 에서 Install 을 누른 뒤 실행하세요.", "확인");
                HotfixHybridClrInstaller.OpenInstallerWindow();
                return;
            }

            if (!SettingsUtil.Enable)
            {
                EditorUtility.DisplayDialog("HybridCLR 빌드 준비", "HybridCLR 설정(enable)이 꺼져 있습니다. HybridCLR/Settings... 에서 켠 뒤 실행하세요.", "확인");
                return;
            }

            //== 임시 플레이어 빌드를 하므로 몇 분 걸릴 수 있습니다. 그 빌드에서 주입 훅이 지문과 슬롯 시그니처를 기록합니다.
            //== Generate/All 은 임시 빌드 뒤에 AOT 제네릭 참조 파일(Assets 아래의 .cs)을 씁니다. 처음 실행하거나 내용이 바뀌면 그 파일이 플레이어 스크립트를 바꿔,
            //== 방금 임시 빌드에 기록한 지문과 출시 빌드의 지문이 달라집니다(출시 빌드가 브리지 검사에서 멈춤). 내용이 바뀌었으면 한 번 더 실행하라고 알립니다.
            string referencePath = Application.dataPath + "/" + SettingsUtil.HybridCLRSettings.outputAOTGenericReferenceFile;
            string referenceBefore = ReadTextOrNull(referencePath);
            DateTime started = DateTime.UtcNow;
            PrebuildCommand.GenerateAll();
            if (!string.Equals(referenceBefore, ReadTextOrNull(referencePath), StringComparison.Ordinal))
            {
                string changed = "Generate All 이 AOT 제네릭 참조 파일(" + SettingsUtil.HybridCLRSettings.outputAOTGenericReferenceFile + ")을 새로 만들었거나 바꿨습니다. "
                                 + "이 파일도 플레이어 스크립트라, 방금 임시 빌드에 기록한 지문과 출시 빌드의 지문이 달라집니다. 스크립트 컴파일이 끝난 뒤 이 메뉴를 한 번 더 실행하세요.";
                Debug.LogWarning("[Hotfix] " + changed);
                EditorUtility.DisplayDialog("HybridCLR 빌드 준비", changed, "확인");
                return;
            }

            //== 기록이 이번 실행에서 실제로 갱신됐는지 보고, 맞으면 MethodBridge.inc 의 해시를 적어 둡니다(뒤에 다른 대상으로 MethodBridge 만 다시 만든 경우를 잡음).
            if (HotfixHybridClr.FinishGenerate(started, HotfixHybridClr.BridgeRecordPath, SettingsUtil.GeneratedCppDir + "/MethodBridge.inc", out string message))
            {
                Debug.Log("[Hotfix] " + message);
            }
            else
            {
                Debug.LogWarning("[Hotfix] " + message);
                EditorUtility.DisplayDialog("HybridCLR 빌드 준비", message, "확인");
            }
        }

        private static string ReadTextOrNull(string path)
        {
            try
            {
                return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        [MenuItem(GenerateMenu, true)]
        private static bool ValidateGenerateAll()
        {
            return !EditorApplication.isCompiling && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        #endregion

        #region Private Helpers

        private static bool IsLibil2cppInstalled()
        {
            InstallerController installer = new InstallerController();
            return installer.HasInstalledHybridCLR() && installer.PackageVersion == installer.InstalledLibil2cppVersion;
        }

        private static bool IsIl2cppTarget()
        {
            try
            {
                NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));
                return PlayerSettings.GetScriptingBackend(target) == ScriptingImplementation.IL2CPP;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion
    }
}
