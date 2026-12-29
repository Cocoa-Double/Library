using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mono.Cecil;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Player;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// Suggest Patch Targets 메뉴입니다. 기준 빌드 이후 소스에서 바뀐 주입 함수를 찾아 목록과 패치 스텁을 패치 소스 폴더의 Suggested/ 에 만듭니다.
    /// </summary>
    /// <remarks>
    /// 지금 소스를 플레이어 설정으로 따로 컴파일(PlayerBuildInterface.CompilePlayerScripts, Temp 폴더)해 비교합니다. 에디터 컴파일 결과는 UNITY_EDITOR 블록 때문에 플레이어와 IL 이 달라 쓰지 않습니다.
    /// 스텁은 자동 diff 의 결과일 뿐이라 바로 배포하지 말고, 고친 부분만 남겨 [HotfixPatch] 패치로 다듬으세요.
    /// </remarks>
    public static class HotfixSuggestMenu
    {
        #region Constants

        private const string MenuPath = HotfixSettings.MenuRoot + "바뀐 함수 찾기 (Suggest Patch Targets)";
        private const string SuggestedFolder = "Suggested";

        #endregion

        #region Menu Items

        [MenuItem(MenuPath, false, 360)]
        private static void Suggest()
        {
            string folder = HotfixBuildFolders.PickBuildFolder("기준 빌드 폴더(HotfixBuilds/빌드 ID)");
            if (folder == null)
            {
                return;
            }

            string temp = Path.GetFullPath(Path.Combine("Temp", "CocoaHotfixSuggest"));
            try
            {
                HotfixMap map = HotfixBuildFolders.ReadMap(folder);
                EditorUtility.DisplayProgressBar("Hotfix", "플레이어 스크립트 컴파일", 0.3f);
                AtomicFile.TryDeleteDirectory(temp);
                Directory.CreateDirectory(temp);
                BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
                ScriptCompilationSettings settings = new ScriptCompilationSettings
                {
                    group = BuildPipeline.GetBuildTargetGroup(target),
                    target = target,
                    //== 기준 빌드와 같은 조건(DEVELOPMENT_BUILD 등)으로 컴파일해야 바뀌지 않은 함수가 바뀐 것으로 잡히지 않습니다.
                    options = map.development ? ScriptCompilationOptions.DevelopmentBuild : ScriptCompilationOptions.None
                };

                ScriptCompilationResult compiled = PlayerBuildInterface.CompilePlayerScripts(settings, temp);
                if (compiled.assemblies == null || compiled.assemblies.Count == 0)
                {
                    throw new InvalidOperationException("플레이어 스크립트를 컴파일하지 못했습니다. 콘솔의 컴파일 오류를 확인하세요.");
                }

                EditorUtility.DisplayProgressBar("Hotfix", "IL 비교", 0.7f);
                Write(map, temp);
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("Suggest Patch Targets 실패", e.Message, "확인");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        #endregion

        #region Private Helpers

        private static void Write(HotfixMap map, string compiledFolder)
        {
            DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(compiledFolder);
            List<AssemblyDefinition> current = new List<AssemblyDefinition>();
            try
            {
                for (int i = 0; i < map.assemblies.Count; i++)
                {
                    string path = Path.Combine(compiledFolder, map.assemblies[i].name + ".dll");
                    if (File.Exists(path))
                    {
                        //== 비교할 메서드만 읽히도록 Deferred 로 읽습니다. 스텁에 원본 소스 줄을 옮기려고 PDB 가 있으면 함께 읽습니다.
                        string pdb = Path.ChangeExtension(path, ".pdb");
                        current.Add(AssemblyDefinition.ReadAssembly(path, new ReaderParameters
                        {
                            AssemblyResolver = resolver, ReadingMode = ReadingMode.Deferred, InMemory = true, ReadSymbols = File.Exists(pdb)
                        }));
                    }
                }

                List<HotfixSuggestion> changed = HotfixSuggest.FindChanged(map, current);
                string output = Path.Combine(HotfixSettings.ProjectPath(HotfixSettings.instance.PatchSourceFolder), SuggestedFolder);
                Directory.CreateDirectory(output);
                StringBuilder summary = new StringBuilder($"기준 빌드 {map.buildId} 이후 바뀐 주입 함수 {changed.Count} 개\n");
                for (int i = 0; i < changed.Count; i++)
                {
                    HotfixSuggestion suggestion = changed[i];
                    summary.Append("- [").Append(suggestion.Change).Append("] ").Append(suggestion.Slot.method).Append('\n');
                    if (suggestion.Current != null)
                    {
                        string file = Path.Combine(output, suggestion.Slot.field + "_" + Sanitize(suggestion.Slot.name) + ".cs.txt");
                        File.WriteAllText(file, HotfixSuggest.CreateStub(suggestion), AtomicFile.Utf8NoBom);
                    }
                }

                summary.Append("\n스텁은 .cs.txt 로 만들었습니다(그대로는 컴파일되지 않음). 고친 것만 .cs 로 바꿔 패치 소스 폴더에 두고 패치 빌드를 하세요.\n");
                summary.Append("async·코루틴은 시작 메서드만 비교하므로 상태 기계 안쪽만 바뀐 경우는 찾지 못합니다.\n");
                File.WriteAllText(Path.Combine(output, "suggest-report.txt"), summary.ToString(), AtomicFile.Utf8NoBom);
                Debug.Log("[Hotfix] " + summary);
                EditorUtility.RevealInFinder(Path.Combine(output, "suggest-report.txt"));
            }
            finally
            {
                for (int i = 0; i < current.Count; i++)
                {
                    current[i].Dispose();
                }

                resolver.Dispose();
            }
        }

        private static string Sanitize(string name)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                builder.Append(char.IsLetterOrDigit(name[i]) ? name[i] : '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
