using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mono.Cecil;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 패치 빌더 메뉴입니다. 패치 소스 폴더(기본 프로젝트 루트의 HotfixPatches)를 기준 빌드에 맞춰 컴파일하고 재작성해 CocoaHotfixPatch.dll 을 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para><b>출시 빌드용</b>(Cocoa/Lib/Hotfix/패치 빌드): 기준 빌드 폴더를 고르면 이전 산출물을 지우고, 저장소에서 그 빌드의 어셈블리를 Library 캐시로 복원한 뒤
    /// ① 주입된 DLL 을 publicize 한 참조(본문 없음)를 만들고 ② 패치 소스를 그 빌드의 DLL 들로(기준 빌드의 development 여부에 맞춘 정의로) 컴파일하고
    /// ③ HotfixPatchRewriter 로 접근 통로 치환·Apply 생성·금지 호출 검사를 한 뒤 ④ {기준 빌드}/patch/ 에 DLL 과 게시 명세(publish.json, code 항목에 빌드 ID 포함)를 씁니다.
    /// 서명·게시는 다음 단계입니다(개발용: 메뉴 "게시 명세로 폴더에 게시", 출시용: PatchSignerCli).</para>
    /// <para><b>게시 명세는 채널 전체</b>: 매니페스트는 채널의 스냅숏이라, code 항목만 든 명세를 그대로 게시하면 그 채널의 config·table·catalog 항목과 인라인 설정·킬 스위치가 철회됩니다.
    /// 그래서 그 자리에 이전 publish.json 이 있으면 code 항목만 이번 빌드 것으로 바꾸고 나머지(채널, appId, 다른 항목, 설정, 킬 스위치, 만료 일수)는 그대로 둡니다(sequence 는 0 — 출력 폴더의 게시본 + 1).
    /// 이전 명세가 없으면 code 항목만 든 명세를 쓰고 경고합니다. 기존 게시본의 명세와 합친 뒤 게시하세요.</para>
    /// <para><b>에디터 시험</b>(Cocoa/Lib/Hotfix/에디터에서 패치 시험): 에디터 주입(설정 "에디터에서도 주입")된 Library/ScriptAssemblies 를 기준으로 같은 과정을 거쳐
    /// Library/CocoaHotfix/EditorTest/ 에 쓰고, Play 모드에 들어가면 서명 없이 올립니다(UNITY_EDITOR 전용 경로, 빌드에는 없음). 끄려면 "에디터 패치 시험 끄기".</para>
    /// <para>패치 소스 폴더는 Assets 밖이라 게임 코드로 컴파일되지 않습니다. 폴더 안의 .cs 를 모두 한 DLL 로 묶습니다.</para>
    /// <para><b>IL2CPP + HybridCLR 기준 빌드</b>: 그 빌드에 잘라낸 AOT DLL 보관본(aot-metadata.json)이 있으면, 패치가 쓰는 제네릭 정의가 든 어셈블리를 골라 patch/aotmeta/ 에 쓰고
    /// code 항목 "aotmeta.{어셈블리}" 로 명세에 넣습니다(<see cref="HotfixAotMetadata"/>). 부팅 때 패치보다 먼저 보충됩니다.</para>
    /// </remarks>
    public static class HotfixPatchBuilder
    {
        #region Constants

        private const string BuildMenu = "Cocoa/Lib/Hotfix/패치 빌드 (기준 빌드 선택)";
        private const string EditorTestMenu = "Cocoa/Lib/Hotfix/에디터에서 패치 시험 (서명 없음)";
        private const string EditorTestOffMenu = "Cocoa/Lib/Hotfix/에디터 패치 시험 끄기";
        private const string EditorTestFolder = "Library/CocoaHotfix/EditorTest";
        //== 런타임(HotfixEditorBridge, UNITY_EDITOR 전용)이 Play 진입 때 읽는 SessionState 키와 같은 값입니다.
        private const string SessionKey = "CocoaLib.Hotfix.EditorPatchPath";

        #endregion

        #region Menu Items

        [MenuItem(BuildMenu, false, 340)]
        private static void BuildForRelease()
        {
            string folder = HotfixBuildFolders.PickBuildFolder("기준 빌드 폴더(HotfixBuilds/빌드 ID)");
            if (folder == null)
            {
                return;
            }

            try
            {
                string output = BuildForBase(folder, out HotfixPatchRewriteResult result);
                ShowResult(result, output);
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("패치 빌드 실패", e.Message, "확인");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        [MenuItem(EditorTestMenu, false, 350)]
        private static void TestInEditor()
        {
            try
            {
                string output = BuildForEditor(out HotfixPatchRewriteResult result);
                if (!result.Success)
                {
                    ShowResult(result, output);
                    return;
                }

                SessionState.SetString(SessionKey, output);
                Debug.LogWarning($"[Hotfix] 에디터 시험 패치를 만들었습니다(슬롯 {result.Patched.Count} 개). Play 모드에서 서명 없이 올립니다: {output}");
                EditorApplication.EnterPlaymode();
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("에디터 패치 시험 실패", e.Message, "확인");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        [MenuItem(EditorTestMenu, true)]
        private static bool ValidateTestInEditor()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling;
        }

        [MenuItem(EditorTestOffMenu, false, 351)]
        private static void TurnOffEditorTest()
        {
            SessionState.EraseString(SessionKey);
            Debug.Log("[Hotfix] 에디터 시험 패치를 껐습니다. 다음 Play 부터 서명된 패치 흐름으로 돌아갑니다.");
        }

        [MenuItem(EditorTestOffMenu, true)]
        private static bool ValidateTurnOffEditorTest()
        {
            return !string.IsNullOrEmpty(SessionState.GetString(SessionKey, string.Empty));
        }

        #endregion

        #region Public API

        /// <summary>출시 기준 빌드 폴더로 패치를 만듭니다. 성공하면 DLL 경로.</summary>
        public static string BuildForBase(string buildFolder, out HotfixPatchRewriteResult result)
        {
            HotfixMap map = HotfixBuildFolders.ReadMap(buildFolder);
            string patchFolder = Path.Combine(buildFolder, HotfixBuildFolders.PatchFolder);
            string output = Path.Combine(patchFolder, HotfixNames.PatchAssemblyName + ".dll");

            //== 이전 명세는 code 항목만 바꿔 다시 쓰려고 읽어 둡니다(채널 전체 스냅숏 보존).
            PatchSigner.PublishSpec previousSpec = ReadPreviousSpec(Path.Combine(patchFolder, PublishSpecFileName));

            //== 실패한 빌드가 이전 성공본(DLL·publish.json)을 남겨 두면 그것을 잘못 서명할 수 있어 먼저 지웁니다.
            DeletePreviousOutputs(patchFolder, output);

            EditorUtility.DisplayProgressBar("Hotfix", "기준 빌드 어셈블리 준비", 0.1f);
            string assemblies = HotfixBuildFolders.GetAssembliesDirectory(buildFolder);
            string publicized = Path.Combine(assemblies, HotfixBuildFolders.PublicizedFolder);

            //== 참조: 보관한 DLL 전부, 그중 주입된 것은 publicize 한 사본.
            Dictionary<string, string> overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dll in Directory.GetFiles(assemblies, "*.dll"))
            {
                overrides[Path.GetFileNameWithoutExtension(dll)] = dll;
            }

            EnsurePublicized(map, assemblies, publicized, overrides);
            result = CompileAndRewrite(map, assemblies, overrides, AssembliesType.PlayerWithoutTestAssemblies, map.development, output);
            List<PatchSigner.PublishSpecFile> metadata = null;
            if (result.Success)
            {
                EditorUtility.DisplayProgressBar("Hotfix", "AOT 메타데이터 고르기", 0.85f);
                metadata = SelectAotMetadata(buildFolder, map, output, result);
            }

            if (result.Success)
            {
                WritePublishSpec(output, map.buildId, previousSpec, metadata);
            }
            else if (previousSpec != null)
            {
                //== 실패하면 서명할 수 있는 publish.json 은 남기지 않되, 사람이 합쳐 둔 이전 명세는 잃지 않게 다른 이름으로 둡니다.
                WriteSpec(Path.Combine(patchFolder, PublishSpecFileName + ".previous"), previousSpec);
                Debug.LogWarning($"[Hotfix] 패치 빌드가 실패해 이전 publish.json 을 {PublishSpecFileName}.previous 로 옮겼습니다. 다음 빌드가 성공하면 다시 합칩니다.");
            }

            return output;
        }

        /// <summary>에디터 주입 결과를 기준으로 시험 패치를 만듭니다.</summary>
        public static string BuildForEditor(out HotfixPatchRewriteResult result)
        {
            HotfixMap map = HotfixEditorInjection.ReadEditorMap();
            if (map.assemblies.Count == 0)
            {
                throw new InvalidOperationException("에디터 주입 기록이 없습니다. 프로젝트 설정 Hotfix 에서 '핫픽스 주입 사용' 과 '에디터에서도 주입' 을 켜고 스크립트를 다시 컴파일하세요.");
            }

            string assemblies = Path.GetFullPath("Library/ScriptAssemblies");
            string publicized = Path.GetFullPath(Path.Combine(EditorTestFolder, HotfixBuildFolders.PublicizedFolder));
            AtomicFile.TryDeleteDirectory(publicized);
            Dictionary<string, string> overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            EnsurePublicized(map, assemblies, publicized, overrides);
            string output = Path.GetFullPath(Path.Combine(EditorTestFolder, HotfixNames.PatchAssemblyName + ".dll"));
            DeletePreviousOutputs(Path.GetDirectoryName(output), output);
            result = CompileAndRewrite(map, assemblies, overrides, AssembliesType.Editor, null, output);
            return output;
        }

        #endregion

        #region Public API - Options

        /// <summary>프로젝트 설정을 패치 재작성 규칙으로 바꿉니다(기본 금지 목록 + 설정의 추가 금지 목록, 금지 이름, 메서드 수 상한).</summary>
        public static HotfixPatchRewriteOptions ToRewriteOptions(HotfixSettings settings)
        {
            HotfixPatchRewriteOptions options = new HotfixPatchRewriteOptions { MaxPatchMethods = settings.MaxPatchMethods };
            if (settings.ExtraForbiddenPrefixes != null)
            {
                options.ForbiddenPrefixes.AddRange(settings.ExtraForbiddenPrefixes);
            }

            if (settings.DeniedNamePatterns != null)
            {
                options.DeniedNamePatterns.AddRange(settings.DeniedNamePatterns);
            }

            return options;
        }

        #endregion

        #region Private Helpers

        private static void EnsurePublicized(HotfixMap map, string assemblies, string publicized, Dictionary<string, string> overrides)
        {
            Directory.CreateDirectory(publicized);
            using (DefaultAssemblyResolver resolver = CreateResolver(assemblies))
            {
                for (int i = 0; i < map.assemblies.Count; i++)
                {
                    string name = map.assemblies[i].name;
                    string target = Path.Combine(publicized, name + ".dll");
                    if (!File.Exists(target))
                    {
                        //== 참조 사본만 만들면 되므로 필요한 부분만 읽고(Deferred), 본문은 비웁니다.
                        using (AssemblyDefinition assembly = ReadDeferred(Path.Combine(assemblies, name + ".dll"), resolver))
                        {
                            HotfixPublicizer.Publicize(assembly);
                            assembly.Write(target);
                        }
                    }

                    overrides[name] = target;
                }
            }
        }

        private static HotfixPatchRewriteResult CompileAndRewrite(HotfixMap map, string assemblies, Dictionary<string, string> overrides, AssembliesType type, bool? development, string output)
        {
            HotfixSettings settings = HotfixSettings.instance;
            string sourceFolder = HotfixSettings.ProjectPath(settings.PatchSourceFolder);
            if (!Directory.Exists(sourceFolder))
            {
                throw new DirectoryNotFoundException($"패치 소스 폴더가 없습니다: {sourceFolder}");
            }

            List<string> sources = new List<string>(Directory.GetFiles(sourceFolder, "*.cs", SearchOption.AllDirectories));
            if (sources.Count == 0)
            {
                throw new InvalidOperationException($"패치 소스(.cs)가 없습니다: {sourceFolder}");
            }

            EditorUtility.DisplayProgressBar("Hotfix", "패치 컴파일", 0.3f);
            List<string> references = HotfixPatchCompiler.CollectReferences(type, overrides, development, map.apiCompatibility, out HashSet<string> defines);
            string compiled = Path.Combine(Path.GetDirectoryName(output), "compiled", HotfixNames.PatchAssemblyName + ".dll");
            if (!HotfixPatchCompiler.Compile(sources, references, defines, compiled, out string log))
            {
                HotfixPatchRewriteResult failed = new HotfixPatchRewriteResult();
                failed.Errors.Add("컴파일 실패:\n" + log);
                return failed;
            }

            EditorUtility.DisplayProgressBar("Hotfix", "패치 재작성", 0.7f);
            //== 재작성기가 호출 대상을 찾아(P/Invoke·InternalCall 검사) 확인하므로 컴파일 참조가 있는 폴더를 모두 넣습니다. 못 찾으면 거부됩니다.
            DefaultAssemblyResolver resolver = CreateResolver(assemblies);
            HashSet<string> referenceDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < references.Count; i++)
            {
                string directory = Path.GetDirectoryName(references[i]);
                if (referenceDirectories.Add(directory))
                {
                    resolver.AddSearchDirectory(directory);
                }
            }

            List<AssemblyDefinition> bases = new List<AssemblyDefinition>();
            try
            {
                for (int i = 0; i < map.assemblies.Count; i++)
                {
                    bases.Add(ReadDeferred(Path.Combine(assemblies, map.assemblies[i].name + ".dll"), resolver));
                }

                using (AssemblyDefinition patch = HotfixInjector.Read(compiled, resolver))
                {
                    HotfixPatchRewriteResult result = HotfixPatchRewriter.Rewrite(patch, bases, map, ToRewriteOptions(settings));
                    if (result.Success)
                    {
                        HotfixInjector.Write(patch, output);
                    }

                    File.WriteAllText(Path.ChangeExtension(output, ".report.txt"), result.ToString() + "\n" + string.Join("\n", result.Patched), AtomicFile.Utf8NoBom);
                    return result;
                }
            }
            finally
            {
                for (int i = 0; i < bases.Count; i++)
                {
                    bases[i].Dispose();
                }

                resolver.Dispose();
            }
        }

        //== 기준 어셈블리는 읽기만 하므로 Deferred + 메모리로 읽습니다(파일을 열어 두지 않음).
        private static AssemblyDefinition ReadDeferred(string path, IAssemblyResolver resolver)
        {
            return AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Deferred, InMemory = true });
        }

        //== IL2CPP + HybridCLR 기준 빌드면 보충 메타데이터를 고릅니다. 보관본이 없는데 패치가 다른 어셈블리의 제네릭을 쓰면 실패로 둡니다(실행 중 예외 대신).
        private static List<PatchSigner.PublishSpecFile> SelectAotMetadata(string buildFolder, HotfixMap map, string output, HotfixPatchRewriteResult result)
        {
            HotfixSettings settings = HotfixSettings.instance;
            if (HotfixAotMetadata.ReadIndex(buildFolder) == null)
            {
                if (map.hybridClr)
                {
                    SortedSet<string> needed;
                    using (ModuleDefinition module = ModuleDefinition.ReadModule(output, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
                    {
                        needed = HotfixAotMetadata.CollectRequiredAssemblies(module, null);
                    }

                    if (needed.Count > 0)
                    {
                        result.Errors.Add($"IL2CPP + HybridCLR 기준 빌드인데 잘라낸 AOT DLL 보관본({HotfixAotMetadataIndex.FileName})이 없어, 패치가 쓰는 제네릭({string.Join(", ", needed)})의 "
                                          + "메타데이터를 넣을 수 없습니다. HybridCLR 를 켠 채로 다시 빌드한 기준 빌드를 쓰세요.");
                    }
                }

                return null;
            }

            Func<byte[], byte[]> strip = settings.StripAotMetadata ? HotfixHybridClr.StripMetadata : null;
            if (settings.StripAotMetadata && strip == null)
            {
                Debug.LogWarning("[Hotfix] HybridCLR 에디터 연동이 없어 AOT 메타데이터를 줄이지 않고 그대로 넣습니다.");
            }

            List<PatchSigner.PublishSpecFile> files;
            string summary;
            try
            {
                files = HotfixAotMetadata.AddToPatch(buildFolder, output, map.buildId, strip, settings.MaxAotMetadataBytes, HotfixBuildFolders.BaseCacheRoot, FacadeDirectories(), out summary);
            }
            catch (InvalidOperationException e)
            {
                result.Errors.Add(e.Message);
                return null;
            }

            if (summary != null)
            {
                Debug.Log("[Hotfix] " + summary);
                result.Warnings.Add(summary);
                File.AppendAllText(Path.ChangeExtension(output, ".report.txt"), "\n" + summary + "\n", AtomicFile.Utf8NoBom);
            }

            return files;
        }

        //== 형식 전달을 따라갈 facade 폴더: HybridCLR 패키지의 Data~/NetStandard(콜백), Unity 설치 폴더의 Mono Facades.
        private static List<string> FacadeDirectories()
        {
            List<string> directories = new List<string>();
            Func<string[]> hook = HotfixHybridClr.FacadeDirectories;
            if (hook != null)
            {
                directories.AddRange(hook() ?? new string[0]);
            }

            string mono = Path.Combine(EditorApplication.applicationContentsPath, "MonoBleedingEdge", "lib", "mono");
            string[] candidates = { "unityaot-linux", "unityaot-macos", "unityaot-win32", "4.7.1-api" };
            for (int i = 0; i < candidates.Length; i++)
            {
                string facades = Path.Combine(mono, candidates[i], "Facades");
                if (Directory.Exists(facades))
                {
                    directories.Add(facades);
                }
            }

            return directories;
        }

        private static void DeletePreviousOutputs(string folder, string output)
        {
            string[] files =
            {
                output, Path.ChangeExtension(output, ".pdb"), Path.ChangeExtension(output, ".report.txt"), Path.Combine(folder, "publish.json")
            };

            for (int i = 0; i < files.Length; i++)
            {
                if (File.Exists(files[i]))
                {
                    File.Delete(files[i]);
                }
            }

            AtomicFile.TryDeleteDirectory(Path.Combine(folder, "compiled"));
            AtomicFile.TryDeleteDirectory(Path.Combine(folder, HotfixAotMetadata.PatchFolder));
        }

        private static DefaultAssemblyResolver CreateResolver(string assemblies)
        {
            DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(assemblies);
            string managed = Path.Combine(EditorApplication.applicationContentsPath, "Managed", "UnityEngine");
            if (Directory.Exists(managed))
            {
                resolver.AddSearchDirectory(managed);
            }

            return resolver;
        }

        //== 서명 단계가 바로 쓸 수 있는 게시 명세를 패치 옆에 씁니다(code 항목, 빌드 ID 포함, PDB 가 있으면 함께).
        private const string PublishSpecFileName = "publish.json";

        //== 명세는 채널 전체 스냅숏입니다. 이전 명세가 있으면 code 항목만 이번 빌드 것으로 바꾸고 나머지는 그대로 둡니다.
        //== 최상위 buildId 는 비웁니다. 채우면 같은 매니페스트의 데이터 항목(설정·테이블)까지 다른 빌드에서 통째로 거부되므로, 빌드 제한은 code 항목에만 둡니다.
        private static void WritePublishSpec(string dllPath, string buildId, PatchSigner.PublishSpec previous, List<PatchSigner.PublishSpecFile> aotMetadata)
        {
            PatchSigner.PublishSpec spec = previous ?? new PatchSigner.PublishSpec { appId = PatchBootOptions.PlatformDefaultAppId };
            spec.buildId = string.Empty;
            spec.sequence = 0;
            spec.files = spec.files ?? new List<PatchSigner.PublishSpecFile>();
            spec.files.RemoveAll(file => file == null || file.kind == PatchKind.Code);
            spec.files.Add(new PatchSigner.PublishSpecFile { kind = PatchKind.Code, id = Path.GetFileName(dllPath), path = Path.GetFileName(dllPath), buildId = buildId });
            string pdb = Path.ChangeExtension(dllPath, ".pdb");
            if (File.Exists(pdb))
            {
                spec.files.Add(new PatchSigner.PublishSpecFile { kind = PatchKind.Code, id = Path.GetFileName(pdb), path = Path.GetFileName(pdb), buildId = buildId });
            }

            if (aotMetadata != null)
            {
                spec.files.AddRange(aotMetadata);
            }

            string specPath = Path.Combine(Path.GetDirectoryName(dllPath), PublishSpecFileName);
            WriteSpec(specPath, spec);
            AtomicFile.TryDelete(specPath + ".previous");
            if (previous == null)
            {
                Debug.LogWarning("[Hotfix] publish.json 을 code 항목만으로 새로 만들었습니다. 매니페스트는 채널 전체 스냅숏이라 그대로 게시하면 그 채널의 config·table·catalog 항목과 "
                                 + "인라인 설정·킬 스위치가 철회됩니다. 지금 게시 중인 명세의 항목·설정을 이 파일에 합친 뒤 게시하세요(sequence 는 기존 게시본 기준으로 오릅니다).");
            }
        }

        private static PatchSigner.PublishSpec ReadPreviousSpec(string path)
        {
            string previous = File.Exists(path) ? path : File.Exists(path + ".previous") ? path + ".previous" : null;
            if (previous == null)
            {
                return null;
            }

            try
            {
                return PatchSigner.ReadSpec(previous);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Hotfix] 이전 {Path.GetFileName(previous)} 를 읽지 못해 새로 만듭니다: {e.Message}");
                return null;
            }
        }

        private static void WriteSpec(string path, PatchSigner.PublishSpec spec)
        {
            File.WriteAllText(path, JsonUtility.ToJson(spec, true), AtomicFile.Utf8NoBom);
        }

        private static void ShowResult(HotfixPatchRewriteResult result, string output)
        {
            if (result.Success)
            {
                Debug.Log($"[Hotfix] 패치를 만들었습니다: {output}\n{string.Join("\n", result.Patched)}");
                EditorUtility.DisplayDialog("패치 빌드", $"슬롯 {result.Patched.Count} 개를 바꾸는 패치를 만들었습니다.\n\n{output}\n\n같은 폴더의 publish.json 으로 서명·게시하세요. "
                    + "명세는 채널 전체 스냅숏입니다 — 지금 게시 중인 config·table·catalog 항목과 설정·킬 스위치가 들어 있는지 확인하세요(없으면 철회됩니다).", "확인");
                EditorUtility.RevealInFinder(output);
            }
            else
            {
                Debug.LogError("[Hotfix] 패치 빌드 실패:\n- " + string.Join("\n- ", result.Errors));
                EditorUtility.DisplayDialog("패치 빌드 실패", string.Join("\n", result.Errors), "확인");
            }
        }

        #endregion
    }
}
