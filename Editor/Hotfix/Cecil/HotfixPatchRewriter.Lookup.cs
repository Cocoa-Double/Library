using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

namespace Cocoa.Lib.Editor.Hotfix
{
    public static partial class HotfixPatchRewriter
    {
        #region Private Helpers - Lookup

        private static Dictionary<string, AssemblyDefinition> ToDictionary(IList<AssemblyDefinition> assemblies)
        {
            Dictionary<string, AssemblyDefinition> result = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);
            for (int i = 0; assemblies != null && i < assemblies.Count; i++)
            {
                result[assemblies[i].Name.Name] = assemblies[i];
            }

            return result;
        }

        //== 메서드 정의를 찾습니다. 기준 빌드 어셈블리는 이름으로 직접(메모리에만 있어 해석기가 모를 수 있음), 그 밖은 패치를 읽은 해석기로. 못 찾으면 null.
        private static MethodDefinition ResolveMethod(MethodReference method, IDictionary<string, AssemblyDefinition> bases)
        {
            MethodReference element = method.GetElementMethod();
            if (element is MethodDefinition definition)
            {
                return definition;
            }

            if (bases != null)
            {
                string scope = ScopeName(element.DeclaringType);
                if (scope != null && bases.TryGetValue(scope, out AssemblyDefinition assembly))
                {
                    TypeDefinition type = assembly.MainModule.GetType(element.DeclaringType.GetElementType().FullName);
                    return type != null ? FindMethod(type, element) : null;
                }
            }

            try
            {
                MethodDefinition resolved = element.Resolve();
                if (resolved != null)
                {
                    return resolved;
                }
            }
            catch (Exception)
            {
                //== 아래 런타임 폴더에서 다시 찾습니다.
            }

            try
            {
                return RuntimeMetadata().Resolve(element);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static TypeDefinition ResolveType(TypeReference type, IDictionary<string, AssemblyDefinition> bases)
        {
            TypeReference element = type.GetElementType();
            if (element is TypeDefinition definition)
            {
                return definition;
            }

            string scope = ScopeName(element);
            if (bases != null && scope != null && bases.TryGetValue(scope, out AssemblyDefinition assembly))
            {
                return assembly.MainModule.GetType(element.FullName);
            }

            try
            {
                TypeDefinition resolved = element.Resolve();
                if (resolved != null)
                {
                    return resolved;
                }
            }
            catch (Exception)
            {
                //== 아래 런타임 폴더에서 다시 찾습니다.
            }

            try
            {
                return RuntimeMetadata().Resolve(element);
            }
            catch (Exception)
            {
                return null;
            }
        }

        //== Unity 패키지의 Mono.Cecil(netstandard 빌드)은 .NET Framework 용 빌드와 달리 GAC·프레임워크 폴더를 스스로 찾지 않습니다. 그래서 검색 폴더에
        //== 런타임 라이브러리가 없는 해석기(기준 빌드 폴더만 넣은 해석기, 메모리에서 만든 모듈의 기본 해석기)로는 mscorlib·System·netstandard 의 타입을 찾지 못해
        //== 모든 패치가 "호출 대상을 찾지 못했습니다" 로 거부됩니다. 모듈의 해석기로 못 찾으면 에디터 런타임의 라이브러리 폴더(와 Facades)에서 한 번 더 찾습니다.
        //== 여기서 찾는 정의는 금지 규칙·시그니처 검사에만 쓰며 패치에 넣지 않습니다.
        private static MetadataResolver RuntimeMetadata()
        {
            lock (RuntimeLock)
            {
                if (_runtimeMetadata == null)
                {
                    DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
                    HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Type[] anchors = { typeof(object), typeof(Uri), typeof(System.Linq.Enumerable) };
                    for (int i = 0; i < anchors.Length; i++)
                    {
                        string location = anchors[i].Assembly.Location;
                        string directory = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
                        if (string.IsNullOrEmpty(directory) || !added.Add(directory))
                        {
                            continue;
                        }

                        resolver.AddSearchDirectory(directory);
                        string facades = Path.Combine(directory, "Facades");
                        if (Directory.Exists(facades) && added.Add(facades))
                        {
                            resolver.AddSearchDirectory(facades);
                        }
                    }

                    _runtimeMetadata = new MetadataResolver(resolver);
                }

                return _runtimeMetadata;
            }
        }

        private static bool TryResolveBase(TypeReference reference, Dictionary<string, AssemblyDefinition> bases, out TypeDefinition definition, out string assemblyName)
        {
            definition = null;
            assemblyName = null;
            if (reference == null || reference is GenericParameter)
            {
                return false;
            }

            TypeReference element = reference.GetElementType();
            assemblyName = ScopeName(element);
            if (assemblyName == null || !bases.TryGetValue(assemblyName, out AssemblyDefinition assembly))
            {
                return false;
            }

            definition = assembly.MainModule.GetType(element.FullName);
            return definition != null;
        }

        private static string ScopeName(TypeReference type)
        {
            TypeReference current = type;
            while (current.DeclaringType != null)
            {
                current = current.DeclaringType;
            }

            IMetadataScope scope = current.Scope;
            if (scope is AssemblyNameReference reference)
            {
                return reference.Name;
            }

            if (scope is ModuleDefinition module)
            {
                return module.Assembly?.Name.Name;
            }

            return null;
        }

        private static MethodReference FindAccessor(AssemblyDefinition baseAssembly, HotfixMap map, string assemblyName, string memberFullName, ModuleDefinition module, out string kind)
        {
            kind = null;
            HotfixMapAssembly mapAssembly = map?.FindAssembly(assemblyName);
            if (mapAssembly == null)
            {
                return null;
            }

            for (int i = 0; i < mapAssembly.accessors.Count; i++)
            {
                HotfixMapAccessor entry = mapAssembly.accessors[i];
                if (entry.member != memberFullName)
                {
                    continue;
                }

                TypeDefinition host = baseAssembly.MainModule.GetType(entry.host);
                if (host == null)
                {
                    return null;
                }

                for (int m = 0; m < host.Methods.Count; m++)
                {
                    if (host.Methods[m].Name == entry.accessor)
                    {
                        kind = entry.kind;
                        return module.ImportReference(host.Methods[m]);
                    }
                }
            }

            return null;
        }

        private static HotfixMapSlot FindSlot(HotfixMapAssembly assembly, string methodFullName)
        {
            for (int i = 0; i < assembly.slots.Count; i++)
            {
                if (assembly.slots[i].method == methodFullName)
                {
                    return assembly.slots[i];
                }
            }

            return null;
        }

        private static FieldDefinition FindField(TypeDefinition type, string name)
        {
            for (int i = 0; i < type.Fields.Count; i++)
            {
                if (type.Fields[i].Name == name)
                {
                    return type.Fields[i];
                }
            }

            return null;
        }

        private static MethodDefinition FindMethod(TypeDefinition type, MethodReference reference)
        {
            //== 제네릭 메서드 인스턴스(Echo<int>)는 열린 참조(Echo<U>)로 비교합니다.
            reference = reference.GetElementMethod();
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition candidate = type.Methods[i];
                if (candidate.Name != reference.Name || candidate.Parameters.Count != reference.Parameters.Count || candidate.HasThis != reference.HasThis
                    || candidate.GenericParameters.Count != reference.GenericParameters.Count)
                {
                    continue;
                }

                //== 정의는 제네릭 매개변수를 이름(T)으로, 참조(MemberRef 서명)는 위치(!0, !!0)로 적습니다. 둘 다 위치로 맞춘 서명 이름으로 비교합니다.
                bool same = SignatureName(candidate.ReturnType) == SignatureName(reference.ReturnType);
                for (int p = 0; p < candidate.Parameters.Count && same; p++)
                {
                    same = SignatureName(candidate.Parameters[p].ParameterType) == SignatureName(reference.Parameters[p].ParameterType);
                }

                if (same)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// 서명 비교용 타입 이름. 수정자는 빼고, 제네릭 매개변수는 위치로(타입 것은 !n, 메서드 것은 !!n), byref·포인터·배열·제네릭 인스턴스는 안쪽까지 같은 규칙으로 적습니다.
        /// 정의(T)와 컴파일러가 낸 참조(!0)를 같은 이름으로 맞춥니다.
        /// </summary>
        public static string SignatureName(TypeReference type)
        {
            TypeReference current = HotfixCecil.StripModifiersThroughByRef(type);
            if (current is GenericParameter parameter)
            {
                return (parameter.Type == GenericParameterType.Method ? "!!" : "!") + parameter.Position.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (current is ByReferenceType byReference)
            {
                return SignatureName(byReference.ElementType) + "&";
            }

            if (current is PointerType pointer)
            {
                return SignatureName(pointer.ElementType) + "*";
            }

            if (current is PinnedType pinned)
            {
                return SignatureName(pinned.ElementType);
            }

            if (current is ArrayType array)
            {
                return SignatureName(array.ElementType) + (array.IsVector ? "[]" : "[" + new string(',', array.Rank - 1) + "]");
            }

            if (current is GenericInstanceType instance)
            {
                System.Text.StringBuilder builder = new System.Text.StringBuilder(SignatureName(instance.ElementType)).Append('<');
                for (int i = 0; i < instance.GenericArguments.Count; i++)
                {
                    builder.Append(i > 0 ? "," : string.Empty).Append(SignatureName(instance.GenericArguments[i]));
                }

                return builder.Append('>').ToString();
            }

            return current?.FullName;
        }

        #endregion
    }
}
