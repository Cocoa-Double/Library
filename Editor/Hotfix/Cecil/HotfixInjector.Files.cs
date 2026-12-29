using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    public sealed partial class HotfixInjector
    {
        #region Public API - Files

        /// <summary>
        /// 여러 DLL 을 하나씩 읽고→주입하고→빌드 ID·map 리소스를 넣고→제자리에 쓰고→닫습니다(PDB 가 옆에 있으면 함께). 이미 주입된 DLL 은 넣어 둔 기록과 지금이 같은지만 확인합니다.
        /// </summary>
        /// <param name="paths">대상 후보 DLL 경로.</param>
        /// <param name="searchDirectories">참조 어셈블리를 찾을 폴더.</param>
        /// <param name="fingerprint">플레이어 지문(<see cref="ComputeFingerprint"/>). 에디터 주입처럼 지문이 없으면 고정 문자열.</param>
        /// <param name="buildId">코드 빌드 ID(어셈블리 ID 를 정렬해 이은 값). 주입·재사용한 것이 없으면 null.</param>
        /// <exception cref="HotfixBuildMismatchException">이미 주입된 DLL 이 지금 빌드와 맞지 않고, 보관한 원본도 없음.</exception>
        public List<HotfixInjectionResult> InjectFiles(IList<string> paths, IList<string> searchDirectories, string fingerprint, out string buildId)
        {
            return InjectFiles(paths, searchDirectories, fingerprint, out buildId, null);
        }

        /// <summary>
        /// <see cref="InjectFiles(IList{string}, IList{string}, string, out string)"/> 에 원본 보관소를 더한 판입니다. pristineDirectory 를 주면 주입하기 전 원본 DLL(과 PDB)을
        /// 주입 결과의 SHA-256 이름으로 보관해 두고, 이미 주입된 DLL 의 기록이 지금 지문과 맞지 않으면(Bee 가 지난 빌드의 출력을 다시 넘김) 보관한 원본으로 되돌려 다시 주입합니다.
        /// 30 일 넘게 쓰지 않은 보관본은 지웁니다.
        /// </summary>
        public List<HotfixInjectionResult> InjectFiles(IList<string> paths, IList<string> searchDirectories, string fingerprint, out string buildId, string pristineDirectory)
        {
            PrunePristine(pristineDirectory);
            List<HotfixInjectionResult> results = new List<HotfixInjectionResult>();
            using (InMemoryAssemblyResolver resolver = new InMemoryAssemblyResolver())
            {
                for (int i = 0; i < searchDirectories.Count; i++)
                {
                    resolver.AddSearchDirectory(searchDirectories[i]);
                }

                for (int i = 0; i < paths.Count; i++)
                {
                    string name = Path.GetFileNameWithoutExtension(paths[i]);
                    if (HotfixTargetSelector.IsAssemblyDenied(name, _options))
                    {
                        continue;
                    }

                    if (IsInjectedFile(paths[i]))
                    {
                        try
                        {
                            results.Add(VerifyInjectedFile(paths[i], fingerprint));
                            continue;
                        }
                        catch (HotfixBuildMismatchException) when (TryRestorePristine(pristineDirectory, paths[i]))
                        {
                            //== 원본으로 되돌렸으니 아래에서 이번 지문으로 다시 주입합니다.
                        }
                    }

                    //== DLL·PDB 를 한 번만 읽어 Cecil 읽기와 원본 보관에 함께 씁니다.
                    byte[] originalDll = File.ReadAllBytes(paths[i]);
                    byte[] originalPdb = ReadPdbOrNull(paths[i]);
                    AssemblyDefinition assembly = Read(originalDll, originalPdb, resolver);
                    try
                    {
                        HotfixInjectionResult result = Inject(assembly);
                        results.Add(result);
                        if (result.Skipped)
                        {
                            continue;
                        }

                        result.Map.fingerprint = fingerprint ?? string.Empty;
                        result.Map.buildId = ComputeAssemblyBuildId(result.AssemblyName, result.ContentHash, fingerprint);
                        SetBuildId(assembly, result.Map.buildId);
                        EmbedMap(assembly, result.Map);
                        Write(assembly, paths[i]);
                        SavePristine(pristineDirectory, paths[i], originalDll, originalPdb);
                    }
                    finally
                    {
                        assembly.Dispose();
                    }
                }
            }

            buildId = CombineBuildIds(results);
            return results;
        }

        /// <summary>DLL 에 주입 표식(__HotfixInjected)이 있는지 Deferred 읽기로 봅니다.</summary>
        public static bool IsInjectedFile(string path)
        {
            try
            {
                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, HotfixCecil.Deferred()))
                {
                    return module.GetType(HotfixNames.InjectedMarkerType) != null;
                }
            }
            catch (BadImageFormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// 이미 주입된 DLL 의 넣어 둔 map 기록을 읽고, 지금 내용 해시·지문으로 다시 계산한 ID 가 BuildId 상수·기록과 같은지 확인합니다.
        /// </summary>
        /// <exception cref="HotfixBuildMismatchException">기록이 없거나 내용·지문·ID 가 다름.</exception>
        public static HotfixInjectionResult VerifyInjectedFile(string path, string fingerprint)
        {
            using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, HotfixCecil.Deferred()))
            {
                //== 빌드 ID 는 어셈블리 이름으로 만들었으므로 파일 이름이 아니라 어셈블리 이름으로 다시 계산합니다.
                string name = assembly.Name.Name;
                HotfixMapAssembly map = ReadEmbeddedMap(assembly);
                string stored = ReadBuildId(assembly.MainModule.GetType(HotfixNames.SlotsType));
                if (map == null || string.IsNullOrEmpty(stored))
                {
                    throw Mismatch(name, "주입 기록(map 리소스 또는 BuildId)이 없습니다. 다른 버전의 주입기가 만든 DLL 일 수 있습니다.");
                }

                string contentHash = ComputeContentHash(assembly);
                if (contentHash != map.contentHash)
                {
                    throw Mismatch(name, "주입 뒤 내용이 바뀌었습니다.");
                }

                string expected = ComputeAssemblyBuildId(name, contentHash, fingerprint);
                if (stored != map.buildId || expected != stored)
                {
                    throw Mismatch(name, "이번 빌드의 플레이어 지문(Unity 버전·백엔드·플랫폼·다른 스크립트 DLL)과 주입 당시 지문이 다릅니다.");
                }

                return new HotfixInjectionResult
                {
                    AssemblyName = name, Reused = true, Map = map, ContentHash = contentHash, HybridClr = assembly.MainModule.GetType(HotfixNames.HybridClrMarkerType) != null
                };
            }
        }

        /// <summary>어셈블리에 넣어 둔 map 기록. 없으면 null.</summary>
        public static HotfixMapAssembly ReadEmbeddedMap(AssemblyDefinition assembly)
        {
            for (int i = 0; i < assembly.MainModule.Resources.Count; i++)
            {
                if (assembly.MainModule.Resources[i] is EmbeddedResource resource && resource.Name == MapResourceName)
                {
                    string json = AtomicFile.Utf8NoBom.GetString(resource.GetResourceData());
                    return UnityEngine.JsonUtility.FromJson<HotfixMapAssembly>(json);
                }
            }

            return null;
        }

        /// <summary>
        /// 파일이 주입 후보인지 빠르게 봅니다. CocoaLib.Hotfix 를 참조하거나(속성을 쓰려면 참조가 필요) ExtraAssemblies 에 있는 어셈블리만 끝까지 읽습니다.
        /// </summary>
        public bool IsCandidateFile(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (HotfixTargetSelector.IsAssemblyDenied(name, _options))
            {
                return false;
            }

            if (HotfixInjectionOptions.MatchesName(name, _options.ExtraAssemblies))
            {
                return true;
            }

            try
            {
                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, HotfixCecil.Deferred()))
                {
                    for (int i = 0; i < module.AssemblyReferences.Count; i++)
                    {
                        if (module.AssemblyReferences[i].Name == "CocoaLib.Hotfix")
                        {
                            return true;
                        }
                    }
                }
            }
            catch (BadImageFormatException)
            {
                //== .NET 어셈블리가 아닌 파일입니다.
            }

            return false;
        }

        /// <summary>파일을 메모리로 읽습니다(같은 경로에 다시 쓸 수 있게). 옆에 .pdb 가 있으면 심볼도 읽습니다.</summary>
        public static AssemblyDefinition Read(string path, IAssemblyResolver resolver)
        {
            return Read(File.ReadAllBytes(path), ReadPdbOrNull(path), resolver);
        }

        /// <summary>DLL 을 쓰고, 심볼을 읽었으면 PDB 도 함께 씁니다.</summary>
        public static void Write(AssemblyDefinition assembly, string path)
        {
            bool symbols = assembly.MainModule.HasSymbols;
            using (FileStream dll = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                if (symbols)
                {
                    using (FileStream pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.Create, FileAccess.Write))
                    {
                        assembly.Write(dll, new WriterParameters { WriteSymbols = true, SymbolStream = pdb, SymbolWriterProvider = new PortablePdbWriterProvider() });
                    }
                }
                else
                {
                    assembly.Write(dll);
                }
            }
        }

        #endregion

        #region Private Helpers - Files

        private static byte[] ReadPdbOrNull(string dllPath)
        {
            string pdbPath = Path.ChangeExtension(dllPath, ".pdb");
            return File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;
        }

        //== 메모리의 DLL(과 PDB)을 읽습니다. 읽을 수 없는 형식의 PDB(Windows 전용 PDB 등)는 버리고 IL 만 다룹니다.
        private static AssemblyDefinition Read(byte[] bytes, byte[] pdb, IAssemblyResolver resolver)
        {
            ReaderParameters parameters = new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate };
            if (pdb != null)
            {
                parameters.ReadSymbols = true;
                parameters.SymbolStream = new MemoryStream(pdb);
            }

            try
            {
                return AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), parameters);
            }
            catch (Exception) when (parameters.ReadSymbols)
            {
                return AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
            }
        }

        #endregion

        #region Private Helpers - Pristine Store

        //== 주입 결과 파일의 SHA-256 을 이름으로 원본을 보관합니다.
        private static void SavePristine(string directory, string injectedPath, byte[] originalDll, byte[] originalPdb)
        {
            if (directory == null || originalDll == null)
            {
                return;
            }

            Directory.CreateDirectory(directory);
            string key = HashUtil.Sha256Hex(File.ReadAllBytes(injectedPath));
            File.WriteAllBytes(Path.Combine(directory, key + ".dll"), originalDll);
            if (originalPdb != null)
            {
                File.WriteAllBytes(Path.Combine(directory, key + ".pdb"), originalPdb);
            }
        }

        //== 이미 주입된 파일의 원본이 보관돼 있으면 되돌립니다.
        private static bool TryRestorePristine(string directory, string injectedPath)
        {
            if (directory == null)
            {
                return false;
            }

            string key = HashUtil.Sha256Hex(File.ReadAllBytes(injectedPath));
            string dll = Path.Combine(directory, key + ".dll");
            if (!File.Exists(dll))
            {
                return false;
            }

            File.Copy(dll, injectedPath, true);
            File.SetLastWriteTimeUtc(dll, DateTime.UtcNow);
            string pdb = Path.Combine(directory, key + ".pdb");
            string targetPdb = Path.ChangeExtension(injectedPath, ".pdb");
            if (File.Exists(pdb))
            {
                //== 쓴 시각을 DLL 과 함께 갱신해, 오래된 보관본 정리(PrunePristine)가 아직 쓰는 PDB 만 먼저 지우지 않게 합니다.
                File.Copy(pdb, targetPdb, true);
                File.SetLastWriteTimeUtc(pdb, DateTime.UtcNow);
            }

            return true;
        }

        private static void PrunePristine(string directory)
        {
            if (directory == null || !Directory.Exists(directory))
            {
                return;
            }

            DateTime limit = DateTime.UtcNow.AddDays(-30);
            foreach (string file in Directory.GetFiles(directory))
            {
                if (File.GetLastWriteTimeUtc(file) < limit)
                {
                    AtomicFile.TryDelete(file);
                }
            }
        }

        //== 참조 어셈블리를 파일을 열어 둔 채가 아니라 메모리로 읽습니다. 열어 두면 Windows 에서 뒤이어 같은 파일(다른 대상 DLL)을 쓸 수 없습니다.
        private sealed class InMemoryAssemblyResolver : BaseAssemblyResolver
        {
            private readonly Dictionary<string, AssemblyDefinition> _cache = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);

            public override AssemblyDefinition Resolve(AssemblyNameReference name)
            {
                if (_cache.TryGetValue(name.FullName, out AssemblyDefinition cached))
                {
                    return cached;
                }

                AssemblyDefinition assembly = Resolve(name, HotfixCecil.Deferred(this));
                _cache[name.FullName] = assembly;
                return assembly;
            }

            protected override void Dispose(bool disposing)
            {
                foreach (AssemblyDefinition assembly in _cache.Values)
                {
                    assembly.Dispose();
                }

                _cache.Clear();
                base.Dispose(disposing);
            }
        }

        #endregion
    }
}
