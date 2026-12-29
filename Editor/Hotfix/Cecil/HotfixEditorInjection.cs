using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 에디터 컴파일 결과(Library/ScriptAssemblies)에도 주입해 Play 모드에서 패치를 시험하게 하는 실험적 기능입니다(설정 "에디터에서도 주입", 기본 꺼짐).
    /// </summary>
    /// <remarks>
    /// <para>
    /// CompilationPipeline.assemblyCompilationFinished 에서는 오류 없이 컴파일된 DLL 경로만 모으고, 이번 컴파일이 모두 끝난 compilationFinished 에서 한꺼번에 주입합니다.
    /// 어셈블리 하나가 끝난 시점에는 Bee 가 아직 다른 어셈블리를 컴파일하며 그 DLL 을 참조로 읽고 있을 수 있기 때문입니다. 주입은 공개 API 를 바꾸지 않아 참조 어셈블리가 그대로이므로
    /// 다시 컴파일 → 다시 주입 루프는 생기지 않는다고 봅니다.
    /// </para>
    /// <para>
    /// <b>한계</b>: Unity 가 compilationFinished 뒤에 출력 DLL 을 다시 복사하거나 도메인 리로드 전에 덮어쓰면 주입이 사라집니다. 그래서 주입한 어셈블리 이름을 SessionState 에 적어 두고,
    /// 도메인을 다시 읽은 뒤 그 DLL 에 주입 표식이 없으면 "덮어써짐" 경고를 냅니다. 이 기능은 시험용이며 출시 빌드의 주입은 언제나 빌드 훅이 합니다.
    /// </para>
    /// <para>
    /// 에디터 전용 어셈블리와 테스트 어셈블리(TestRunner 어셈블리나 nunit.framework 를 참조)는 주입하지 않습니다. 어셈블리마다 hotfix-map 을
    /// Library/CocoaHotfix/Editor/{이름}.hotfix-map.json 에 남겨 에디터 시험 패치 빌드가 기준으로 씁니다. 지문은 고정값 "editor" 라 빌드 ID 는 어셈블리 내용만 따릅니다.
    /// 다시 컴파일했는데 더 이상 주입하지 않게 된 어셈블리(대상 없음, 설정을 끔)의 기록은 지우고, 기록을 읽을 때도 DLL 이 없거나 주입 표식이 없으면 지웁니다(옛 기록으로 시험 패치를 만들지 않게).
    /// </para>
    /// </remarks>
    [InitializeOnLoad]
    public static class HotfixEditorInjection
    {
        #region Constants

        public const string MapFolder = HotfixSettings.LibraryFolder + "/Editor";
        public const string EditorFingerprint = "editor";
        private const string MapSuffix = ".hotfix-map.json";
        private const string InjectedKey = "CocoaLib.Hotfix.EditorInjected";

        #endregion

        #region Static Fields

        private static readonly List<string> Compiled = new List<string>();

        #endregion

        #region Constructors

        static HotfixEditorInjection()
        {
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
            CompilationPipeline.compilationFinished += OnCompilationFinished;
            EditorApplication.delayCall += CheckOverwritten;
        }

        #endregion

        #region Public API

        /// <summary>에디터 주입 기록을 모아 하나의 map 으로 돌려줍니다.</summary>
        public static HotfixMap ReadEditorMap()
        {
            HotfixMap map = new HotfixMap { buildId = EditorFingerprint, fingerprint = EditorFingerprint, development = true };
            string folder = Path.GetFullPath(MapFolder);
            if (!Directory.Exists(folder))
            {
                return map;
            }

            List<string> ids = new List<string>();
            foreach (string path in Directory.GetFiles(folder, "*" + MapSuffix))
            {
                //== 읽기 자체가 실패하면(다른 프로세스가 쓰는 중, 권한 등) 이번에는 건너뛰고 지우지 않습니다. 다음 읽기에서 다시 봅니다.
                string text;
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    continue;
                }

                HotfixMapAssembly assembly = null;
                try
                {
                    assembly = JsonUtility.FromJson<HotfixMapAssembly>(text);
                }
                catch (Exception)
                {
                    //== 내용이 깨진 기록은 아래에서 지웁니다.
                }

                string dll = assembly != null && !string.IsNullOrEmpty(assembly.name) ? Path.GetFullPath(Path.Combine("Library/ScriptAssemblies", assembly.name + ".dll")) : null;
                bool injected;
                try
                {
                    injected = dll != null && File.Exists(dll) && HotfixInjector.IsInjectedFile(dll);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    //== DLL 을 지금 읽을 수 없으면(컴파일러가 쓰는 중) 기록을 지우지 않고 건너뜁니다.
                    continue;
                }

                if (injected)
                {
                    map.assemblies.Add(assembly);
                    ids.Add(assembly.buildId);
                }
                else
                {
                    //== 더 이상 주입되지 않은(또는 지워진) 어셈블리의 옛 기록입니다.
                    AtomicFile.TryDelete(path);
                }
            }

            if (ids.Count > 0)
            {
                map.buildId = HotfixInjector.CombineBuildIds(ids);
            }

            return map;
        }

        #endregion

        #region Private Helpers

        private static void OnAssemblyCompiled(string outputPath, CompilerMessage[] messages)
        {
            //== 플레이어 빌드의 스크립트 컴파일(Library/Bee/PlayerScriptAssemblies)도 이 이벤트를 냅니다. 그 DLL 에 에디터 지문으로 주입하면
            //== 빌드 훅이 "이미 주입된 DLL 이 이번 빌드와 맞지 않습니다" 로 빌드를 멈추므로, 에디터용 출력(Library/ScriptAssemblies)만 받습니다.
            if (BuildPipeline.isBuildingPlayer || !IsEditorOutput(outputPath))
            {
                return;
            }

            HotfixSettings settings = HotfixSettings.instance;
            if (settings.Enabled && settings.InjectInEditor && !HasErrors(messages))
            {
                Compiled.Add(Path.GetFullPath(outputPath));
            }
        }

        private static bool IsEditorOutput(string outputPath)
        {
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                return string.Equals(directory, Path.GetFullPath("Library/ScriptAssemblies"), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void OnCompilationFinished(object context)
        {
            if (BuildPipeline.isBuildingPlayer)
            {
                Compiled.Clear();
                return;
            }

            if (Compiled.Count == 0)
            {
                return;
            }

            List<string> paths = new List<string>(Compiled);
            Compiled.Clear();
            HotfixSettings settings = HotfixSettings.instance;
            if (!settings.Enabled || !settings.InjectInEditor)
            {
                return;
            }

            //== 어셈블리 정보는 이번 컴파일 동안 한 번만 읽습니다.
            Dictionary<string, UnityEditor.Compilation.Assembly> assemblies = new Dictionary<string, UnityEditor.Compilation.Assembly>(StringComparer.Ordinal);
            UnityEditor.Compilation.Assembly[] all = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
            for (int i = 0; i < all.Length; i++)
            {
                assemblies[all[i].name] = all[i];
            }

            HotfixInjector injector = new HotfixInjector(HotfixBuildFolders.ToInjectionOptions(settings));
            List<string> injected = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                string name = Path.GetFileNameWithoutExtension(path);
                assemblies.TryGetValue(name, out UnityEditor.Compilation.Assembly info);
                if (info == null || (info.flags & AssemblyFlags.EditorAssembly) != 0 || IsTestAssembly(info) || !File.Exists(path))
                {
                    continue;
                }

                try
                {
                    if (HotfixInjector.IsInjectedFile(path))
                    {
                        continue;
                    }

                    if (!injector.IsCandidateFile(path))
                    {
                        DeleteMap(name);
                        continue;
                    }

                    List<string> directories = HotfixBuildHook.SearchDirectories(Path.GetDirectoryName(path));
                    List<HotfixInjectionResult> results = injector.InjectFiles(new[] { path }, directories, EditorFingerprint, out string buildId);
                    if (buildId == null || results.Count == 0)
                    {
                        //== 다시 컴파일한 결과 주입할 함수가 없어졌습니다. 옛 기록을 남기면 시험 패치가 없는 슬롯을 가리킵니다.
                        DeleteMap(name);
                        continue;
                    }

                    Directory.CreateDirectory(MapFolder);
                    File.WriteAllText(Path.Combine(MapFolder, name + MapSuffix), JsonUtility.ToJson(results[0].Map, true));
                    injected.Add(name);
                    Debug.Log($"[Hotfix] 에디터 주입: {name} 함수 {results[0].Map.slots.Count} 개(빌드 {buildId}).");
                }
                catch (Exception e)
                {
                    Debug.LogError($"[Hotfix] 에디터 주입 실패({name}): {e}");
                }
            }

            if (injected.Count > 0)
            {
                SessionState.SetString(InjectedKey, string.Join(";", injected));
            }
        }

        //== 도메인을 다시 읽은 뒤, 방금 주입한 DLL 이 덮어써졌는지 봅니다.
        private static void CheckOverwritten()
        {
            string list = SessionState.GetString(InjectedKey, string.Empty);
            if (string.IsNullOrEmpty(list))
            {
                return;
            }

            SessionState.EraseString(InjectedKey);
            string[] names = list.Split(';');
            for (int i = 0; i < names.Length; i++)
            {
                string path = Path.GetFullPath(Path.Combine("Library/ScriptAssemblies", names[i] + ".dll"));
                if (File.Exists(path) && !HotfixInjector.IsInjectedFile(path))
                {
                    Debug.LogWarning($"[Hotfix] 에디터 주입이 덮어써졌습니다({names[i]}). 이 Unity 버전에서는 에디터 주입이 동작하지 않을 수 있습니다. 출시 빌드의 주입(빌드 훅)과는 상관없습니다.");
                }
            }
        }

        private static void DeleteMap(string assemblyName)
        {
            AtomicFile.TryDelete(Path.Combine(MapFolder, assemblyName + MapSuffix));
        }

        private static bool HasErrors(CompilerMessage[] messages)
        {
            for (int i = 0; messages != null && i < messages.Length; i++)
            {
                if (messages[i].type == CompilerMessageType.Error)
                {
                    return true;
                }
            }

            return false;
        }

        //== 이름이 아니라 테스트 어셈블리로 선언됐는지로 판정합니다: 테스트 러너 어셈블리를 참조하거나, asmdef 가 UNITY_INCLUDE_TESTS 제약·TestAssemblies 참조를 적은 경우입니다.
        //== 컴파일 참조 목록의 nunit.framework 나 정의 기호 UNITY_INCLUDE_TESTS 는 보지 않습니다. 테스트 프레임워크가 설치된 프로젝트에서는 에디터 컴파일 때
        //== 보통 어셈블리에도 들어 있어, 그것으로 판정하면 모든 어셈블리가 테스트로 분류돼 에디터 주입이 아무 일도 하지 않습니다.
        private static bool IsTestAssembly(UnityEditor.Compilation.Assembly assembly)
        {
            for (int i = 0; assembly.assemblyReferences != null && i < assembly.assemblyReferences.Length; i++)
            {
                string name = assembly.assemblyReferences[i].name;
                if (name == "UnityEngine.TestRunner" || name == "UnityEditor.TestRunner")
                {
                    return true;
                }
            }

            try
            {
                string asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);
                if (string.IsNullOrEmpty(asmdef) || !File.Exists(asmdef))
                {
                    return false;
                }

                AsmdefTestInfo info = JsonUtility.FromJson<AsmdefTestInfo>(File.ReadAllText(asmdef));
                return info != null && (Contains(info.defineConstraints, "UNITY_INCLUDE_TESTS") || Contains(info.optionalUnityReferences, "TestAssemblies"));
            }
            catch (Exception)
            {
                //== asmdef 를 읽지 못하면 보통 어셈블리로 봅니다.
                return false;
            }
        }

        private static bool Contains(string[] values, string value)
        {
            for (int i = 0; values != null && i < values.Length; i++)
            {
                if (string.Equals(values[i], value, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        //== asmdef 에서 테스트 어셈블리 표시만 읽습니다.
        [Serializable]
        private sealed class AsmdefTestInfo
        {
            public string[] defineConstraints;
            public string[] optionalUnityReferences;
        }

        #endregion
    }
}
