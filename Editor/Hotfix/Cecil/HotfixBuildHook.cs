using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 플레이어 빌드에서 스크립트 DLL 이 컴파일된 직후(IPostBuildPlayerScriptDLLs) 핫픽스 분기를 주입하고, 그 빌드를 기준 빌드 폴더에 보관합니다.
    /// </summary>
    /// <remarks>
    /// <para><b>DLL 위치</b>: BuildReport.GetFiles() 중 PlayerScriptAssemblies 폴더의 DLL 을 쓰고, 없으면 Library/Bee/PlayerScriptAssemblies 를 봅니다
    /// (Unity 2021.2 이후 Bee 빌드의 출력 폴더. Unity 6.0~6.3 에서 경로가 같은지 확인 필요). 여기서 고친 DLL 을 UnityLinker 와 IL2CPP·Mono 패키징이 이어서 씁니다.</para>
    /// <para><b>스크립트만 컴파일하는 경로</b>: report.summary.outputPath 가 비어 있으면(CompilePlayerScripts 등) 주입하지 않습니다. 대체 폴더(Bee)의 DLL 은 이번 빌드 시작 뒤에 쓰인 것만 씁니다.</para>
    /// <para><b>빌드 ID 와 이중 주입</b>: 어셈블리마다 내용 해시와 플레이어 지문(Unity 버전·백엔드·플랫폼·development·모든 스크립트 DLL 의 MVID)으로 ID 를 만듭니다.
    /// Bee 증분 빌드가 이미 주입된 DLL 을 넘기면 다시 주입하지 않고 안에 넣어 둔 기록과 지금 지문이 같은지 확인하며, 다르면 BuildFailedException 으로 멈추고 Clean Build 를 안내합니다.</para>
    /// <para><b>IL2CPP</b>: 인터프리터(정의 기호 COCOALIB_HYBRIDCLR, 이번 범위 밖)가 없으면 패치를 실행할 수 없어 기본으로 주입을 건너뜁니다. 설정 "IL2CPP 에서도 주입(측정용)" 으로 강제할 수 있습니다.</para>
    /// <para><b>보존</b>: 생성물에는 주입기가 [Preserve] 를 붙이고, 그 위의 보존 범위는 설정 PreserveMode 로 link.xml 에 적습니다(IUnityLinkerProcessor, <see cref="HotfixLinkXml"/>). 기본은 생성물만입니다.</para>
    /// <para>"모든 함수 자동 주입" 이 켜져 있으면 빌드마다 주입한 함수 수를 콘솔 경고로 남깁니다.</para>
    /// </remarks>
    public sealed class HotfixBuildHook : IPostBuildPlayerScriptDLLs, IUnityLinkerProcessor
    {
        #region Constants

        private const string LogTag = "[Hotfix]";
        private const string BeeFolder = "Library/Bee/PlayerScriptAssemblies";

        #endregion

        #region Static Fields

        //== 같은 빌드 안에서 주입 단계가 링커 단계에 넘기는 값입니다.
        private static List<HotfixInjectionResult> _lastResults;

        #endregion

        #region IOrderedCallback

        public int callbackOrder
        {
            get { return 0; }
        }

        #endregion

        #region IPostBuildPlayerScriptDLLs

        public void OnPostBuildPlayerScriptDLLs(BuildReport report)
        {
            _lastResults = null;
            try
            {
                Inject(report);
            }
            catch (BuildFailedException)
            {
                throw;
            }
            catch (HotfixBuildMismatchException e)
            {
                //== Bee 증분 빌드가 다른 조건에서 주입한 DLL 을 넘겼습니다. 섞인 빌드 ID 로 출시하지 않게 빌드를 멈춥니다.
                throw new BuildFailedException(e.Message);
            }
            catch (Exception e)
            {
                //== 주입·보관 중 다른 예외(파일 잠김, 읽을 수 없는 DLL 등)도 빌드를 멈춥니다. 콜백 예외는 Unity 가 로그만 남기고 빌드를 이어 갈 수 있어,
                //== 반쯤 주입된 DLL·기록 없는 빌드가 출시되지 않게 BuildFailedException 으로 감쌉니다.
                throw new BuildFailedException($"{LogTag} 주입 중 예외로 빌드를 멈춥니다: {e}");
            }
        }

        private static void Inject(BuildReport report)
        {
            HotfixSettings settings = HotfixSettings.instance;
            if (!settings.Enabled)
            {
                return;
            }

            if (!CanRunPatches(report) && !settings.InjectIl2cppWithoutInterpreter)
            {
                Debug.Log($"{LogTag} IL2CPP 빌드에 패치 실행기(인터프리터)가 없어 주입을 건너뜁니다. 데이터 패치는 그대로 동작합니다.");
                return;
            }

            //== 스크립트만 컴파일하는 경로(CompilePlayerScripts 등)는 출력 경로가 없습니다. 실제 플레이어 빌드에서만 주입합니다.
            if (string.IsNullOrEmpty(report.summary.outputPath))
            {
                return;
            }

            List<string> dlls = FindPlayerScriptDlls(report);
            if (dlls.Count == 0)
            {
                Debug.LogWarning($"{LogTag} 플레이어 스크립트 DLL 을 찾지 못해 주입하지 못했습니다({BeeFolder}). Unity 버전의 빌드 출력 경로를 확인하세요.");
                return;
            }

            HotfixInjector injector = new HotfixInjector(HotfixBuildFolders.ToInjectionOptions(settings));
            List<string> candidates = new List<string>();
            for (int i = 0; i < dlls.Count; i++)
            {
                if (injector.IsCandidateFile(dlls[i]))
                {
                    candidates.Add(dlls[i]);
                }
            }

            bool development = (report.summary.options & BuildOptions.Development) != 0;
            ScriptingImplementation backend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.FromBuildTargetGroup(report.summary.platformGroup));
            string environment = $"unity={Application.unityVersion};backend={backend};platform={report.summary.platform};development={(development ? 1 : 0)}";
            //== 지문: 이 빌드의 모든 플레이어 스크립트 DLL 과 미리 컴파일된 관리 DLL(Assets/Plugins 등). 주입하지 않은 코드만 바뀐 빌드도 다른 ID 를 받습니다.
            List<string> fingerprintInputs = new List<string>(dlls);
            fingerprintInputs.AddRange(PrecompiledUserAssemblies());
            string fingerprint = HotfixInjector.ComputeFingerprint(environment, fingerprintInputs);

            string directory = Path.GetDirectoryName(dlls[0]);
            List<HotfixInjectionResult> results;
            string buildId;
            //== 주입 전 원본을 Library 에 보관해 두면, Bee 가 이미 주입된 DLL 을 다른 지문의 빌드에 다시 넘겨도 원본으로 되돌려 다시 주입합니다(Clean Build 없이).
            results = injector.InjectFiles(candidates, SearchDirectories(directory), fingerprint, out buildId, PristineDirectory);
            for (int i = 0; i < results.Count; i++)
            {
                for (int k = 0; results[i].Warnings != null && k < results[i].Warnings.Count; k++)
                {
                    Debug.LogWarning($"{LogTag} {results[i].AssemblyName}: {results[i].Warnings[k]}");
                }
            }

            if (buildId == null)
            {
                Debug.Log($"{LogTag} 주입할 함수가 없습니다([Hotfixable] 또는 [assembly: Hotfixable] + 자동 주입).");
                return;
            }

            HotfixMap map = new HotfixMap
            {
                buildId = buildId,
                fingerprint = fingerprint,
                environment = environment,
                development = development,
                apiCompatibility = HotfixBuildFolders.CurrentApiCompatibility(),
                note = $"Unity {Application.unityVersion}, {report.summary.platform}, {backend}{(development ? ", Development" : string.Empty)}"
            };
            string folder = HotfixBuildFolders.Archive(map, directory, results, settings.ArchivePdb);
            _lastResults = results;
            int injected = HotfixInjectionReport.CountInjected(results);
            Debug.Log($"{LogTag} 빌드 {buildId}: 함수 {injected} 개에 주입했습니다. 기준 빌드: {folder}");

            if (settings.AutoInjectAll)
            {
                Debug.LogWarning(HotfixWarningDialog.IsKorean
                    ? $"{LogTag} 모든 함수 자동 주입이 켜져 있습니다. 이번 빌드에서 {injected} 개 함수에 원격 패치 분기가 들어갔습니다(빌드 {buildId}). 보고서: {Path.Combine(folder, HotfixInjectionReport.FileName)}"
                    : $"{LogTag} Automatic injection for all methods is on. {injected} methods received a remote patch branch in this build ({buildId}). Report: {Path.Combine(folder, HotfixInjectionReport.FileName)}");
            }
        }

        #endregion

        #region IUnityLinkerProcessor

        //== 주입하지 않은 빌드도 빈 link.xml 을 써서 언제나 실제 파일 경로를 돌려줍니다.
        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            string xml = HotfixLinkXml.Build(_lastResults, HotfixSettings.instance.PreserveMode);
            string path = Path.GetFullPath(Path.Combine("Library", "CocoaHotfix", "link.xml"));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            return path;
        }

        #endregion

        #region Private Helpers

        private static bool CanRunPatches(BuildReport report)
        {
#if COCOALIB_HYBRIDCLR
            return true;
#else
            NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(report.summary.platformGroup);
            return PlayerSettings.GetScriptingBackend(target) != ScriptingImplementation.IL2CPP;
#endif
        }

        private static List<string> FindPlayerScriptDlls(BuildReport report)
        {
            List<string> dlls = new List<string>();
            try
            {
                BuildFile[] files = report.GetFiles();
                for (int i = 0; i < files.Length; i++)
                {
                    string path = files[i].path;
                    if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && path.Replace('\\', '/').Contains("PlayerScriptAssemblies") && File.Exists(path))
                    {
                        dlls.Add(path);
                    }
                }
            }
            catch (Exception)
            {
                //== 이 시점에는 보고서에 파일 목록이 아직 없을 수 있습니다.
            }

            //== 대체 폴더(Bee 출력)는 지난 빌드의 DLL·지금은 없는 어셈블리가 남아 있을 수 있어, 이번 플레이어 빌드의 어셈블리 이름 집합에 든 DLL 만 씁니다.
            if (dlls.Count == 0 && Directory.Exists(BeeFolder))
            {
                HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
                UnityEditor.Compilation.Assembly[] assemblies = UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.PlayerWithoutTestAssemblies);
                for (int i = 0; i < assemblies.Length; i++)
                {
                    names.Add(assemblies[i].name);
                }

                string[] files = Directory.GetFiles(Path.GetFullPath(BeeFolder), "*.dll");
                for (int i = 0; i < files.Length; i++)
                {
                    if (names.Contains(Path.GetFileNameWithoutExtension(files[i])))
                    {
                        dlls.Add(files[i]);
                    }
                }
            }

            return dlls;
        }

        //== 주입 전 원본 보관 폴더(빌드마다 오래된 것은 정리).
        private static string PristineDirectory
        {
            get { return Path.GetFullPath(Path.Combine("Library", "CocoaHotfix", "pristine")); }
        }

        private static List<string> PrecompiledUserAssemblies()
        {
            List<string> result = new List<string>();
            try
            {
                string[] paths = UnityEditor.Compilation.CompilationPipeline.GetPrecompiledAssemblyPaths(UnityEditor.Compilation.CompilationPipeline.PrecompiledAssemblySources.UserAssembly);
                for (int i = 0; paths != null && i < paths.Length; i++)
                {
                    if (File.Exists(paths[i]))
                    {
                        result.Add(paths[i]);
                    }
                }
            }
            catch (Exception)
            {
                //== 지문에서 빠질 뿐입니다.
            }

            return result;
        }

        //== 값 타입이 ref struct 인지 확인하려고 참조 어셈블리를 찾는 폴더. 못 찾으면 주입기는 안전한 쪽(생성 델리게이트)을 고릅니다.
        private static List<string> SearchDirectories(string scriptDirectory)
        {
            List<string> directories = new List<string> { scriptDirectory };
            string contents = EditorApplication.applicationContentsPath;
            string[] candidates =
            {
                Path.Combine(contents, "Managed"),
                Path.Combine(contents, "Managed", "UnityEngine"),
                Path.Combine(contents, "NetStandard", "ref", "2.1.0"),
                Path.Combine(contents, "NetStandard", "compat", "2.1.0", "shims", "netfx")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (Directory.Exists(candidates[i]))
                {
                    directories.Add(candidates[i]);
                }
            }

            return directories;
        }

        #endregion
    }
}
