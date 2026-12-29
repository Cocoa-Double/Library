using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UnityEngine;

using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>기준 빌드에 보관한 잘라낸 AOT DLL 목록(aot-metadata.json)입니다. IL2CPP + HybridCLR 빌드에만 있습니다. 파일은 store/{sha256}.dll 에 둡니다.</summary>
    [Serializable]
    public sealed class HotfixAotMetadataIndex
    {
        public const string FileName = "aot-metadata.json";

        /// <summary>빌드 대상(BuildTarget 이름).</summary>
        public string target;

        /// <summary>보관 시각(UTC).</summary>
        public string createdAt;

        public List<HotfixAotMetadataFile> files = new List<HotfixAotMetadataFile>();

        public HotfixAotMetadataFile Find(string name)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (files[i] != null && string.Equals(files[i].name, name, StringComparison.Ordinal))
                {
                    return files[i];
                }
            }

            return null;
        }
    }

    [Serializable]
    public sealed class HotfixAotMetadataFile
    {
        /// <summary>어셈블리 이름(확장자 없음).</summary>
        public string name;

        /// <summary>잘라낸 DLL 의 SHA-256.</summary>
        public string sha256;

        public long size;
    }

    /// <summary>
    /// IL2CPP + HybridCLR 의 AOT 메타데이터 보충: 기준 빌드에 잘라낸 AOT DLL 을 보관하고, 패치가 쓰는 제네릭 정의가 든 어셈블리를 골라 code 항목 "aotmeta.{어셈블리}" 로 넣고,
    /// 서명 직전에 그 바이트가 보관본(또는 그 메타데이터만 남긴 결과)과 같은지 확인합니다.
    /// </summary>
    /// <remarks>
    /// <para><b>고르는 규칙(보수적)</b>: 재작성까지 끝난 패치 DLL 의 시그니처·기반 타입·인터페이스·필드·지역 변수·명령어 피연산자에 나오는 제네릭 인스턴스(TypeSpec·MethodSpec,
    /// 안쪽에 중첩된 것 포함)의 제네릭 정의가 든 어셈블리를 모읍니다. 참조 어셈블리(netstandard 등)의 형식 전달(type forward)은 보관한 AOT DLL 로 따라가 실제 정의 어셈블리를 찾습니다.
    /// AOT 빌드에 이미 있는 인스턴스도 포함될 수 있지만(어느 인스턴스가 AOT 에 있는지는 IL2CPP 결과를 봐야 알 수 있음), 보충은 이미 있는 것에 영향을 주지 않으므로 크기만 늘어납니다.</para>
    /// <para><b>서명 직전 검사</b>: 보충 메타데이터의 제네릭 메서드 본문은 HybridCLR 가 해석 실행하므로 "메타데이터만 쓰여 안전" 하지 않습니다. 그래서 이름만 보지 않고,
    /// 바이트가 그 기준 빌드의 보관본과 해시가 같거나, 보관본을 HybridCLR 의 AOTAssemblyMetadataStripper 로 줄인 결과와 같아야 서명합니다(줄이기는 서명하는 PC 에도 HybridCLR 가 있어야 다시 만들 수 있음).</para>
    /// </remarks>
    public static class HotfixAotMetadata
    {
        #region Constants

        /// <summary>패치 결과 폴더 안의 AOT 메타데이터 폴더.</summary>
        public const string PatchFolder = "aotmeta";

        #endregion

        #region Public API - Archive

        /// <summary>잘라낸 AOT DLL 폴더의 DLL 을 저장소에 넣고 기준 빌드 폴더에 aot-metadata.json 을 씁니다.</summary>
        public static HotfixAotMetadataIndex Archive(string buildFolder, string strippedDirectory, string target)
        {
            string store = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(buildFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), HotfixBuildFolders.StoreFolder);
            Directory.CreateDirectory(store);
            HotfixAotMetadataIndex index = new HotfixAotMetadataIndex { target = target, createdAt = PatchVersion.FormatUtc(DateTime.UtcNow) };
            string[] dlls = Directory.GetFiles(strippedDirectory, "*.dll", SearchOption.TopDirectoryOnly);
            Array.Sort(dlls, StringComparer.Ordinal);
            for (int i = 0; i < dlls.Length; i++)
            {
                index.files.Add(new HotfixAotMetadataFile
                {
                    name = Path.GetFileNameWithoutExtension(dlls[i]),
                    sha256 = HotfixBuildFolders.StoreFile(store, dlls[i], ".dll"),
                    size = new FileInfo(dlls[i]).Length
                });
            }

            File.WriteAllText(Path.Combine(buildFolder, HotfixAotMetadataIndex.FileName), JsonUtility.ToJson(index, true), AtomicFile.Utf8NoBom);
            return index;
        }

        /// <summary>기준 빌드의 aot-metadata.json. 없으면 null(Mono 빌드, HybridCLR 를 쓰지 않은 빌드).</summary>
        public static HotfixAotMetadataIndex ReadIndex(string buildFolder)
        {
            string path = Path.Combine(buildFolder, HotfixAotMetadataIndex.FileName);
            return File.Exists(path) ? JsonUtility.FromJson<HotfixAotMetadataIndex>(File.ReadAllText(path)) : null;
        }

        /// <summary>보관한 AOT DLL 을 cacheRoot/{빌드 폴더 이름}-aot/ 에 복원하고 그 경로를 돌려줍니다.</summary>
        public static string Restore(string buildFolder, HotfixAotMetadataIndex index, string cacheRoot)
        {
            string name = Path.GetFileName(Path.GetFullPath(buildFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string store = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(buildFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), HotfixBuildFolders.StoreFolder);
            string target = Path.Combine(cacheRoot, name + "-aot");
            Directory.CreateDirectory(target);
            for (int i = 0; i < index.files.Count; i++)
            {
                HotfixBuildFolders.Restore(store, index.files[i].sha256, ".dll", Path.Combine(target, index.files[i].name + ".dll"));
            }

            return target;
        }

        #endregion

        #region Public API - Select

        /// <summary>
        /// 패치가 쓰는 제네릭 인스턴스의 정의가 든 어셈블리 이름(패치 자신 제외, 정렬). aotDirectory 가 있으면 그 폴더의 AOT DLL 로 형식 전달을 따라가고, 그 폴더에 있는 이름만 돌려줍니다.
        /// </summary>
        public static SortedSet<string> CollectRequiredAssemblies(ModuleDefinition patch, string aotDirectory)
        {
            return CollectRequiredAssemblies(patch, aotDirectory, null, out _);
        }

        /// <summary>
        /// 위와 같되 보관본에 없는 어셈블리(netstandard 같은 facade)는 facadeDirectories 에서 찾아 형식 전달을 따라갑니다. 끝까지 따라가도 보관본의 정의에 닿지 못한
        /// "어셈블리:타입" 은 unresolved 에 넣습니다(패치 빌더는 이를 오류로 봄 — 조용히 빠지면 실행 중 제네릭 예외).
        /// </summary>
        public static SortedSet<string> CollectRequiredAssemblies(ModuleDefinition patch, string aotDirectory, IList<string> facadeDirectories, out List<string> unresolved)
        {
            unresolved = new List<string>();
            SortedSet<string> scopes = new SortedSet<string>(StringComparer.Ordinal);
            GenericScopeCollector collector = new GenericScopeCollector(patch, scopes);
            collector.Run();
            if (string.IsNullOrEmpty(aotDirectory))
            {
                return scopes;
            }

            SortedSet<string> result = new SortedSet<string>(StringComparer.Ordinal);
            ModuleLoader loader = new ModuleLoader(aotDirectory, facadeDirectories);
            try
            {
                foreach (KeyValuePair<string, string> pair in collector.Definitions)
                {
                    string defining = FollowForwards(pair.Key, pair.Value, loader, 0);
                    if (defining != null && loader.IsArchived(defining))
                    {
                        result.Add(defining);
                    }
                    else
                    {
                        unresolved.Add(pair.Key + ":" + pair.Value);
                    }
                }
            }
            finally
            {
                loader.Dispose();
            }

            return result;
        }

        /// <summary>
        /// 패치 빌더 단계: 기준 빌드가 IL2CPP + HybridCLR 면 필요한 AOT 메타데이터를 patchFolder/aotmeta/ 에 쓰고 게시 명세 항목을 돌려줍니다. 기준 빌드에 보관본이 없으면 빈 목록.
        /// 줄이기(strip)가 null 이면 보관본 그대로 넣습니다. 항목 하나가 상한을 넘거나, 제네릭 정의를 보관본에서 찾지 못하면(facade 로도) 예외(패치 빌드 실패).
        /// </summary>
        public static List<PatchSigner.PublishSpecFile> AddToPatch(string buildFolder, string patchDll, string buildId, Func<byte[], byte[]> strip, long maxBytes, string cacheRoot, out string summary)
        {
            return AddToPatch(buildFolder, patchDll, buildId, strip, maxBytes, cacheRoot, null, out summary);
        }

        /// <summary>facade 폴더(형식 전달을 따라갈 netstandard 등)를 함께 받는 판.</summary>
        public static List<PatchSigner.PublishSpecFile> AddToPatch(string buildFolder, string patchDll, string buildId, Func<byte[], byte[]> strip, long maxBytes, string cacheRoot,
                                                                   IList<string> facadeDirectories, out string summary)
        {
            List<PatchSigner.PublishSpecFile> files = new List<PatchSigner.PublishSpecFile>();
            summary = null;
            HotfixAotMetadataIndex index = ReadIndex(buildFolder);
            if (index == null)
            {
                return files;
            }

            string aot = Restore(buildFolder, index, cacheRoot);
            SortedSet<string> required;
            List<string> unresolved;
            //== 모두 읽는 방식(Immediate)은 특성 인자의 열거형을 정의까지 찾아가다 실패하므로 필요한 부분만 읽습니다(Deferred). Unity 패키지의 Mono.Cecil 은 프레임워크 폴더를 스스로 찾지 않으므로,
            //== 이 패치가 실제로 돌아갈 기준 빌드의 AOT DLL 보관본(mscorlib 등)과 facade 폴더를 참조 폴더로 넣습니다.
            using (DefaultAssemblyResolver resolver = new DefaultAssemblyResolver())
            {
                resolver.AddSearchDirectory(aot);
                for (int i = 0; facadeDirectories != null && i < facadeDirectories.Count; i++)
                {
                    if (Directory.Exists(facadeDirectories[i]))
                    {
                        resolver.AddSearchDirectory(facadeDirectories[i]);
                    }
                }

                using (ModuleDefinition module = ModuleDefinition.ReadModule(patchDll, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true, AssemblyResolver = resolver }))
                {
                    required = CollectRequiredAssemblies(module, aot, facadeDirectories, out unresolved);
                }
            }

            if (unresolved.Count > 0)
            {
                throw new InvalidOperationException($"패치가 쓰는 제네릭의 정의 어셈블리를 기준 빌드의 AOT DLL 보관본에서 찾지 못했습니다({string.Join(", ", unresolved)}). "
                                                    + "netstandard 같은 facade 는 HybridCLR 패키지(Data~/NetStandard)나 Unity 설치 폴더에서 찾습니다. 보충 메타데이터 없이 보내면 실행 중 예외가 나므로 패치를 만들지 않습니다.");
            }

            string outputFolder = Path.Combine(Path.GetDirectoryName(patchDll), PatchFolder);
            AtomicFile.TryDeleteDirectory(outputFolder);
            long total = 0;
            List<string> sizes = new List<string>();
            foreach (string name in required)
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(aot, name + ".dll"));
                if (strip != null)
                {
                    bytes = strip(bytes);
                }

                if (maxBytes > 0 && bytes.Length > maxBytes)
                {
                    throw new InvalidOperationException($"AOT 메타데이터 {name} 가 {bytes.Length} 바이트로 상한 {maxBytes} 를 넘습니다. 설정 'AOT 메타데이터 줄이기' 를 켜거나 상한을 올리세요(런타임 상한도 함께).");
                }

                Directory.CreateDirectory(outputFolder);
                File.WriteAllBytes(Path.Combine(outputFolder, name + ".dll"), bytes);
                total += bytes.Length;
                sizes.Add($"{name} {bytes.Length / 1024} KB");
                files.Add(new PatchSigner.PublishSpecFile
                {
                    kind = PatchKind.Code,
                    id = HotfixNames.AotMetadataPrefix + name,
                    path = PatchFolder + "/" + name + ".dll",
                    buildId = buildId
                });
            }

            summary = $"AOT 메타데이터 {files.Count} 개, {total} 바이트{(strip != null ? "(줄임)" : string.Empty)}: {string.Join(", ", sizes)}. "
                      + $"기기에서 보충하면 약 {EstimateMemory(total) / (1024 * 1024)} MB(파일 크기의 약 {MemoryFactor} 배)를 쓰고 앱을 끌 때까지 해제되지 않습니다. "
                      + "패치가 쓰는 제네릭 정의가 든 어셈블리를 보수적으로 고른 것이라 이미 AOT 에 있는 조합도 포함될 수 있습니다(슬롯 델리게이트와 같은 인스턴스는 뺌).";
            return files;
        }

        /// <summary>보충한 메타데이터가 쓰는 메모리의 대략적인 배수(HybridCLR 문서: dll 크기의 약 6 배).</summary>
        public const int MemoryFactor = 6;

        /// <summary>보충 메타데이터 바이트로 기기 메모리를 대략 셉니다.</summary>
        public static long EstimateMemory(long bytes)
        {
            return bytes * MemoryFactor;
        }

        #endregion

        #region Public API - Validate

        /// <summary>
        /// 서명 직전 검사: buildId 의 기준 빌드에 그 어셈블리의 보관본이 있고, 바이트가 보관본과 같거나 보관본을 줄인 결과(strip)와 같은지. 문제 목록(비면 통과).
        /// </summary>
        public static IList<string> Validate(string assemblyName, byte[] data, string buildFolder, Func<byte[], byte[]> strip)
        {
            List<string> problems = new List<string>();
            if (data == null || data.Length < 2 || data[0] != (byte)'M' || data[1] != (byte)'Z')
            {
                problems.Add("PE 형식이 아닙니다.");
                return problems;
            }

            HotfixAotMetadataIndex index = Directory.Exists(buildFolder) ? ReadIndex(buildFolder) : null;
            if (index == null)
            {
                problems.Add($"기준 빌드에 {HotfixAotMetadataIndex.FileName} 가 없습니다(IL2CPP + HybridCLR 로 보관한 빌드가 아님): {buildFolder}");
                return problems;
            }

            HotfixAotMetadataFile file = index.Find(assemblyName);
            if (file == null)
            {
                problems.Add($"기준 빌드에 보관한 AOT 어셈블리 목록에 {assemblyName} 가 없습니다.");
                return problems;
            }

            string actual = HashUtil.Sha256Hex(data);
            if (HashUtil.HexEquals(actual, file.sha256))
            {
                return problems;
            }

            string store = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(buildFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), HotfixBuildFolders.StoreFolder);
            string original = Path.Combine(store, file.sha256 + ".dll");
            if (strip == null || !File.Exists(original))
            {
                problems.Add($"{assemblyName} 가 기준 빌드의 보관본과 다릅니다(줄인 메타데이터를 확인하려면 이 PC 에도 HybridCLR 와 store/ 가 있어야 합니다).");
                return problems;
            }

            if (!HashUtil.HexEquals(actual, HashUtil.Sha256Hex(strip(File.ReadAllBytes(original)))))
            {
                problems.Add($"{assemblyName} 가 기준 빌드의 보관본과도, 그것을 줄인 결과와도 다릅니다.");
            }

            return problems;
        }

        /// <summary>서명 도구용: buildId 로 기준 빌드 폴더를 찾아 검사합니다.</summary>
        public static IList<string> ValidateForBuild(string assemblyName, byte[] data, string buildId)
        {
            if (string.IsNullOrEmpty(buildId))
            {
                return new List<string> { "AOT 메타데이터 항목에 buildId 가 없습니다." };
            }

            return Validate(assemblyName, data, HotfixBuildFolders.GetBuildFolder(buildId), HotfixHybridClr.StripMetadata);
        }

        #endregion

        #region Private Helpers

        //== 형식 전달(ExportedType)을 따라 실제로 정의한 어셈블리 이름을 찾습니다. 그 어셈블리를 찾지 못했거나 정의·전달이 모두 없으면 null.
        private static string FollowForwards(string scope, string fullName, ModuleLoader loader, int depth)
        {
            if (depth > 8)
            {
                return null;
            }

            ModuleDefinition module = loader.Load(scope);
            if (module == null)
            {
                return null;
            }

            if (module.GetType(fullName) != null)
            {
                return scope;
            }

            for (int i = 0; i < module.ExportedTypes.Count; i++)
            {
                ExportedType exported = module.ExportedTypes[i];
                if (exported.FullName == fullName && exported.Scope is AssemblyNameReference target)
                {
                    return FollowForwards(target.Name, fullName, loader, depth + 1);
                }
            }

            return null;
        }

        //== 보관한 AOT DLL 폴더를 먼저, 없으면 facade 폴더에서 어셈블리를 읽습니다. netstandard 는 HybridCLR 패키지의 netstandard2.1/2.0.dll 도 봅니다.
        private sealed class ModuleLoader : IDisposable
        {
            private readonly string _aotDirectory;
            private readonly IList<string> _facades;
            private readonly Dictionary<string, ModuleDefinition> _loaded = new Dictionary<string, ModuleDefinition>(StringComparer.Ordinal);

            public ModuleLoader(string aotDirectory, IList<string> facades)
            {
                _aotDirectory = aotDirectory;
                _facades = facades ?? new List<string>();
            }

            public bool IsArchived(string name)
            {
                return File.Exists(Path.Combine(_aotDirectory, name + ".dll"));
            }

            public ModuleDefinition Load(string name)
            {
                if (_loaded.TryGetValue(name, out ModuleDefinition module))
                {
                    return module;
                }

                string path = Find(name);
                module = path != null ? ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }) : null;
                _loaded.Add(name, module);
                return module;
            }

            public void Dispose()
            {
                foreach (ModuleDefinition module in _loaded.Values)
                {
                    module?.Dispose();
                }
            }

            private string Find(string name)
            {
                string archived = Path.Combine(_aotDirectory, name + ".dll");
                if (File.Exists(archived))
                {
                    return archived;
                }

                List<string> fileNames = new List<string> { name + ".dll" };
                if (name == "netstandard")
                {
                    fileNames.Add("netstandard2.1.dll");
                    fileNames.Add("netstandard2.0.dll");
                }

                for (int d = 0; d < _facades.Count; d++)
                {
                    for (int f = 0; f < fileNames.Count; f++)
                    {
                        string path = string.IsNullOrEmpty(_facades[d]) ? null : Path.Combine(_facades[d], fileNames[f]);
                        if (path != null && File.Exists(path))
                        {
                            return path;
                        }
                    }
                }

                return null;
            }
        }

        //== 패치 모듈에서 제네릭 인스턴스의 정의(어셈블리 이름, 맨 바깥 타입 전체 이름)를 모읍니다.
        private sealed class GenericScopeCollector
        {
            private readonly ModuleDefinition _module;
            private readonly SortedSet<string> _scopes;
            private readonly HashSet<TypeReference> _visited = new HashSet<TypeReference>();

            private readonly HashSet<string> _seenDefinitions = new HashSet<string>(StringComparer.Ordinal);

            //== (어셈블리 이름, 맨 바깥 타입 전체 이름).
            public readonly List<KeyValuePair<string, string>> Definitions = new List<KeyValuePair<string, string>>();

            public GenericScopeCollector(ModuleDefinition module, SortedSet<string> scopes)
            {
                _module = module;
                _scopes = scopes;
            }

            public void Run()
            {
                foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(_module))
                {
                    //== 재작성기가 만든 진입 타입은 슬롯 필드 타입(Func/Action·Sig_N)과 똑같은 인스턴스만 씁니다. 그 인스턴스는 AOT 코드(주입한 분기)가 이미 쓰므로 메타데이터가 필요 없습니다.
                    if (type.Name == HotfixNames.PatchEntryType && type.DeclaringType == null)
                    {
                        continue;
                    }

                    AddType(type.BaseType, 0);
                    for (int i = 0; i < type.Interfaces.Count; i++)
                    {
                        AddType(type.Interfaces[i].InterfaceType, 0);
                    }

                    AddConstraints(type);
                    for (int i = 0; i < type.Fields.Count; i++)
                    {
                        AddType(type.Fields[i].FieldType, 0);
                    }

                    for (int i = 0; i < type.Methods.Count; i++)
                    {
                        AddMethodDefinition(type.Methods[i]);
                    }
                }
            }

            private void AddMethodDefinition(MethodDefinition method)
            {
                AddType(method.ReturnType, 0);
                for (int i = 0; i < method.Parameters.Count; i++)
                {
                    AddType(method.Parameters[i].ParameterType, 0);
                }

                AddConstraints(method);
                if (!method.HasBody)
                {
                    return;
                }

                for (int i = 0; i < method.Body.Variables.Count; i++)
                {
                    AddType(method.Body.Variables[i].VariableType, 0);
                }

                for (int i = 0; i < method.Body.Instructions.Count; i++)
                {
                    object operand = method.Body.Instructions[i].Operand;
                    if (operand is TypeReference type)
                    {
                        AddType(type, 0);
                    }
                    else if (operand is MethodReference called)
                    {
                        AddMethodReference(called);
                    }
                    else if (operand is FieldReference field)
                    {
                        AddType(field.DeclaringType, 0);
                        AddType(field.FieldType, 0);
                    }
                }
            }

            private void AddMethodReference(MethodReference method)
            {
                if (method is GenericInstanceMethod instance)
                {
                    Record(instance.ElementMethod.DeclaringType);
                    for (int i = 0; i < instance.GenericArguments.Count; i++)
                    {
                        AddType(instance.GenericArguments[i], 0);
                    }
                }

                AddType(method.DeclaringType, 0);
                AddType(method.ReturnType, 0);
                for (int i = 0; i < method.Parameters.Count; i++)
                {
                    AddType(method.Parameters[i].ParameterType, 0);
                }
            }

            private void AddConstraints(IGenericParameterProvider provider)
            {
                if (!provider.HasGenericParameters)
                {
                    return;
                }

                for (int i = 0; i < provider.GenericParameters.Count; i++)
                {
                    GenericParameter parameter = provider.GenericParameters[i];
                    for (int c = 0; c < parameter.Constraints.Count; c++)
                    {
                        AddType(parameter.Constraints[c].ConstraintType, 0);
                    }
                }
            }

            private void AddType(TypeReference type, int depth)
            {
                if (type == null || depth > 32 || type is GenericParameter)
                {
                    return;
                }

                if (type is GenericInstanceType instance)
                {
                    if (!_visited.Add(instance))
                    {
                        return;
                    }

                    Record(instance.ElementType);
                    for (int i = 0; i < instance.GenericArguments.Count; i++)
                    {
                        AddType(instance.GenericArguments[i], depth + 1);
                    }

                    //== 바깥 타입이 제네릭 인스턴스인 중첩 타입(Dictionary<K,V>.Enumerator 등)은 ElementType 의 DeclaringType 으로도 들어옵니다.
                    return;
                }

                if (type is TypeSpecification specification)
                {
                    AddType(specification.ElementType, depth + 1);
                }
            }

            //== 제네릭 정의(열린 타입)가 든 어셈블리를 적습니다. 패치 자신은 뺍니다.
            private void Record(TypeReference definition)
            {
                TypeReference element = definition.GetElementType();
                TypeReference outer = element;
                while (outer.DeclaringType != null)
                {
                    outer = outer.DeclaringType;
                }

                string scope = ScopeName(outer);
                if (scope == null)
                {
                    return;
                }

                _scopes.Add(scope);
                if (_seenDefinitions.Add(scope + "|" + outer.FullName))
                {
                    Definitions.Add(new KeyValuePair<string, string>(scope, outer.FullName));
                }
            }

            private string ScopeName(TypeReference type)
            {
                if (type is TypeDefinition definition)
                {
                    return definition.Module == _module ? null : definition.Module.Assembly.Name.Name;
                }

                if (type.Scope is AssemblyNameReference reference)
                {
                    return reference.Name;
                }

                if (type.Scope is ModuleDefinition module)
                {
                    return module == _module ? null : module.Assembly?.Name.Name;
                }

                return null;
            }
        }

        #endregion
    }
}
