using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using UnityEditor;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 서명 도구(PatchSigner)가 code 항목 .dll 을 서명하기 직전에 부르는 검사기를 등록합니다. 패치 빌더가 만든 DLL 인지(진입 타입), 금지 호출이 없는지 다시 봅니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 패치 빌더가 이미 검사하지만, 서명은 다른 PC·CI 에서 따로 할 수 있고 그사이 DLL 이 바뀔 수 있어 서명 직전에 한 번 더 봅니다. 규칙은 프로젝트 설정의 패치 재작성 규칙과 같습니다.
    /// 호출 대상(P/Invoke·InternalCall 여부)을 확인하려고 항목의 buildId 로 기준 빌드 폴더(HotfixBuilds)를 찾아 그 어셈블리와 Unity·시스템 참조 폴더로 해석하며,
    /// 기준 빌드가 없거나 대상을 찾지 못하면 거부합니다(닫힌 쪽).
    /// </para>
    /// <para>AOT 메타데이터 항목("aotmeta.{어셈블리}")은 그 기준 빌드에 보관한 잘라낸 AOT DLL 과 같은 바이트(또는 그것을 줄인 결과)인지 확인합니다(<see cref="HotfixAotMetadata.Validate"/>).</para>
    /// <para>Mono.Cecil 이 없으면 이 어셈블리가 컴파일되지 않아 검사기가 없고, 서명 도구는 code 항목 서명을 거부합니다.</para>
    /// </remarks>
    [InitializeOnLoad]
    public static class HotfixCodeEntryCheck
    {
        #region Constructors

        static HotfixCodeEntryCheck()
        {
            PatchSigner.CodeEntryValidator = ValidateForBuild;
            PatchSigner.AotMetadataValidator = HotfixAotMetadata.ValidateForBuild;
        }

        #endregion

        #region Public API

        /// <summary>
        /// buildId 의 기준 빌드로 패치 DLL 바이트를 검사합니다(프로젝트 설정 규칙). 문제 목록(비면 통과).
        /// </summary>
        public static IList<string> ValidateForBuild(byte[] data, string buildId)
        {
            if (string.IsNullOrEmpty(buildId))
            {
                return new List<string> { "code 항목에 buildId 가 없습니다." };
            }

            string folder = HotfixBuildFolders.GetBuildFolder(buildId);
            if (!Directory.Exists(folder))
            {
                return new List<string> { $"기준 빌드 폴더가 없어 호출 대상을 확인할 수 없습니다: {folder}" };
            }

            HotfixMap map = HotfixBuildFolders.ReadMap(folder);
            string assemblies = HotfixBuildFolders.GetAssembliesDirectory(folder);
            List<string> directories = new List<string> { assemblies };
            directories.AddRange(HotfixPatchCompiler.ResolverDirectories(map.apiCompatibility));

            List<AssemblyDefinition> bases = new List<AssemblyDefinition>();
            try
            {
                for (int i = 0; i < map.assemblies.Count; i++)
                {
                    string path = Path.Combine(assemblies, map.assemblies[i].name + ".dll");
                    if (File.Exists(path))
                    {
                        bases.Add(AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }));
                    }
                }

                HotfixPatchRewriteOptions options = HotfixPatchBuilder.ToRewriteOptions(HotfixSettings.instance);
                options.HybridClr = map.hybridClr;
                return Validate(data, options, bases, directories);
            }
            finally
            {
                for (int i = 0; i < bases.Count; i++)
                {
                    bases[i].Dispose();
                }
            }
        }

        /// <summary>패치 DLL 바이트를 검사합니다(기본 해석기). 문제 목록(비면 통과).</summary>
        public static IList<string> Validate(byte[] data, HotfixPatchRewriteOptions options)
        {
            return Validate(data, options, null, null);
        }

        /// <summary>
        /// 패치 DLL 바이트를 검사합니다. baseAssemblies 는 기준 빌드의 주입된 어셈블리(이름으로 직접 찾음), searchDirectories 는 그 밖의 참조를 찾을 폴더입니다.
        /// </summary>
        public static IList<string> Validate(byte[] data, HotfixPatchRewriteOptions options, IList<AssemblyDefinition> baseAssemblies, IList<string> searchDirectories)
        {
            using (DefaultAssemblyResolver resolver = new DefaultAssemblyResolver())
            {
                for (int i = 0; searchDirectories != null && i < searchDirectories.Count; i++)
                {
                    resolver.AddSearchDirectory(searchDirectories[i]);
                }

                try
                {
                    using (AssemblyDefinition patch = AssemblyDefinition.ReadAssembly(new MemoryStream(data), new ReaderParameters { ReadingMode = ReadingMode.Immediate, AssemblyResolver = resolver }))
                    {
                        return HotfixPatchRewriter.Inspect(patch, options, baseAssemblies);
                    }
                }
                catch (BadImageFormatException e)
                {
                    return new List<string> { ".NET 어셈블리가 아닙니다: " + e.Message };
                }
            }
        }

        #endregion
    }
}
