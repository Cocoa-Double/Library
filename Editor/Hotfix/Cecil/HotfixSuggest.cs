using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>기준 빌드 이후 바뀐 주입 함수 하나입니다.</summary>
    public sealed class HotfixSuggestion
    {
        public string AssemblyName;
        public HotfixMapSlot Slot;

        /// <summary>지금 컴파일 결과의 메서드. 사라졌으면 null.</summary>
        public MethodDefinition Current;

        /// <summary>바뀜, 사라짐 중 하나.</summary>
        public string Change;
    }

    /// <summary>
    /// Suggest Patch Targets 의 순수 로직입니다. 기준 빌드 hotfix-map 의 원래 IL 해시와 지금 컴파일 결과를 비교해 바뀐 주입 함수를 찾고, 패치 스텁 C# 를 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 비교는 주입 분기를 뗀 원래 본문 해시(HotfixIlHash.ComputeOriginal)로 하므로 지금 DLL 이 주입됐든 아니든 같은 기준입니다. 주입하지 않은(기준 빌드에 슬롯이 없는) 함수가 바뀐 것은
    /// 패치할 수 없으므로 찾지 않습니다. 컴파일러가 만든 이름(람다, 상태 기계)은 빌드마다 바뀌어 비교에 쓰지 않으며, async·코루틴은 시작 메서드의 해시만 봅니다
    /// (상태 기계 안쪽만 바뀐 경우는 찾지 못함 — 보고서에 적음).
    /// </para>
    /// <para>
    /// 스텁: [HotfixPatch(typeof(원본 타입), "이름")] 이 붙은 정적 메서드를 원본과 같은 시그니처로 만들고(인스턴스면 첫 인자 self, 구조체는 ref self),
    /// PDB 시퀀스 포인트로 원본 소스 줄을 찾을 수 있으면 지금 소스의 본문을 주석 처리 없이 옮기고 this. 를 self. 로 바꿉니다. 소스를 찾지 못하면 TODO 와 NotImplementedException 입니다.
    /// 옮긴 본문은 사람이 확인해야 합니다(지역 함수, 람다 캡처, base 호출 등은 그대로 동작하지 않을 수 있음).
    /// </para>
    /// </remarks>
    public static class HotfixSuggest
    {
        #region Public API

        public static List<HotfixSuggestion> FindChanged(HotfixMap map, IList<AssemblyDefinition> current)
        {
            List<HotfixSuggestion> result = new List<HotfixSuggestion>();
            Dictionary<string, AssemblyDefinition> byName = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);
            for (int i = 0; i < current.Count; i++)
            {
                byName[current[i].Name.Name] = current[i];
            }

            using (HotfixIlHash.Hasher hasher = new HotfixIlHash.Hasher())
            {
                for (int a = 0; a < map.assemblies.Count; a++)
                {
                    FindChanged(map.assemblies[a], byName, hasher, result);
                }
            }

            return result;
        }

        private static void FindChanged(HotfixMapAssembly mapAssembly, Dictionary<string, AssemblyDefinition> byName, HotfixIlHash.Hasher hasher, List<HotfixSuggestion> result)
        {
            if (!byName.TryGetValue(mapAssembly.name, out AssemblyDefinition assembly))
            {
                return;
            }

            Dictionary<string, MethodDefinition> methods = IndexMethods(assembly);
            for (int s = 0; s < mapAssembly.slots.Count; s++)
            {
                HotfixMapSlot slot = mapAssembly.slots[s];
                if (!methods.TryGetValue(slot.method, out MethodDefinition method))
                {
                    result.Add(new HotfixSuggestion { AssemblyName = mapAssembly.name, Slot = slot, Current = null, Change = "사라짐" });
                    continue;
                }

                if (hasher.ComputeOriginal(method) != slot.ilHash)
                {
                    result.Add(new HotfixSuggestion { AssemblyName = mapAssembly.name, Slot = slot, Current = method, Change = "바뀜" });
                }
            }
        }

        /// <summary>바뀐 함수 하나의 패치 스텁 C# 소스.</summary>
        public static string CreateStub(HotfixSuggestion suggestion)
        {
            MethodDefinition method = suggestion.Current ?? throw new ArgumentException("사라진 함수는 스텁을 만들 수 없습니다.");
            TypeDefinition type = method.DeclaringType;
            string typeName = CSharpName(type);
            StringBuilder parameters = new StringBuilder();
            if (method.HasThis)
            {
                parameters.Append(type.IsValueType ? "ref " : string.Empty).Append(typeName).Append(" self");
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                if (parameters.Length > 0)
                {
                    parameters.Append(", ");
                }

                ParameterDefinition parameter = method.Parameters[i];
                TypeReference parameterType = parameter.ParameterType;
                if (parameterType is ByReferenceType byReference)
                {
                    parameters.Append(parameter.IsOut ? "out " : HasAttribute(parameter, "System.Runtime.CompilerServices.IsReadOnlyAttribute") ? "in " : "ref ");
                    parameterType = byReference.ElementType;
                }

                parameters.Append(CSharpName(parameterType)).Append(' ').Append(string.IsNullOrEmpty(parameter.Name) ? "arg" + i : parameter.Name);
            }

            string returnType = method.ReturnType.MetadataType == MetadataType.Void ? "void" : CSharpName(method.ReturnType);
            string className = Sanitize(type.Name) + "_" + Sanitize(method.Name) + "_Patch";
            string body = TryReadSourceBody(method, out string source);

            StringBuilder builder = new StringBuilder();
            builder.Append("//== Suggest Patch Targets 가 만든 스텁입니다. 기준 빌드 ").Append(suggestion.Slot.field).Append(" (").Append(suggestion.AssemblyName).Append(")\n");
            builder.Append("//== 원본: ").Append(suggestion.Slot.method).Append('\n');
            if (source != null)
            {
                builder.Append("//== 아래 본문은 지금 소스(").Append(source).Append(")에서 옮겼습니다. this. 를 self. 로 바꿨으니 확인한 뒤 빌드하세요.\n");
            }

            builder.Append("using System;\nusing Cocoa.Lib.Hotfix;\n\n");
            builder.Append("public static class ").Append(className).Append("\n{\n");
            builder.Append("    [HotfixPatch(typeof(").Append(typeName).Append("), \"").Append(method.Name).Append("\")]\n");
            builder.Append("    private static ").Append(returnType).Append(' ').Append(Sanitize(method.Name)).Append('(').Append(parameters).Append(")\n");
            if (body != null)
            {
                builder.Append(body);
                if (!body.EndsWith("\n", StringComparison.Ordinal))
                {
                    builder.Append('\n');
                }
            }
            else
            {
                builder.Append("    {\n        //== TODO: 고친 본문을 쓰세요. 인스턴스 멤버는 self 로, private 멤버도 그대로 쓸 수 있습니다.\n        throw new NotImplementedException();\n    }\n");
            }

            builder.Append("}\n");
            return builder.ToString();
        }

        /// <summary>Cecil 타입 이름을 C# 소스에 쓸 수 있는 이름으로 바꿉니다.</summary>
        public static string CSharpName(TypeReference type)
        {
            switch (type.MetadataType)
            {
                case MetadataType.Void: return "void";
                case MetadataType.Boolean: return "bool";
                case MetadataType.Char: return "char";
                case MetadataType.SByte: return "sbyte";
                case MetadataType.Byte: return "byte";
                case MetadataType.Int16: return "short";
                case MetadataType.UInt16: return "ushort";
                case MetadataType.Int32: return "int";
                case MetadataType.UInt32: return "uint";
                case MetadataType.Int64: return "long";
                case MetadataType.UInt64: return "ulong";
                case MetadataType.Single: return "float";
                case MetadataType.Double: return "double";
                case MetadataType.String: return "string";
                case MetadataType.Object: return "object";
            }

            if (type is ArrayType array)
            {
                return CSharpName(array.ElementType) + "[" + new string(',', Math.Max(0, array.Rank - 1)) + "]";
            }

            if (type is ByReferenceType byReference)
            {
                return CSharpName(byReference.ElementType);
            }

            if (type is GenericInstanceType generic)
            {
                StringBuilder builder = new StringBuilder(StripArity(CSharpName(generic.ElementType)));
                builder.Append('<');
                for (int i = 0; i < generic.GenericArguments.Count; i++)
                {
                    builder.Append(i > 0 ? ", " : string.Empty).Append(CSharpName(generic.GenericArguments[i]));
                }

                return builder.Append('>').ToString();
            }

            //== 바깥 타입부터 이어 붙이고 맨 앞에 global:: 을 붙여 패치 소스의 using 과 이름이 겹쳐도 같은 타입을 가리키게 합니다.
            if (type.DeclaringType != null)
            {
                return CSharpName(type.DeclaringType) + "." + type.Name;
            }

            return "global::" + (string.IsNullOrEmpty(type.Namespace) ? type.Name : type.Namespace + "." + type.Name);
        }

        #endregion

        #region Private Helpers

        private static Dictionary<string, MethodDefinition> IndexMethods(AssemblyDefinition assembly)
        {
            Dictionary<string, MethodDefinition> methods = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(assembly.MainModule))
            {
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    methods[type.Methods[i].FullName] = type.Methods[i];
                }
            }

            return methods;
        }

        private static string TryReadSourceBody(MethodDefinition method, out string source)
        {
            source = null;
            if (!method.DebugInformation.HasSequencePoints)
            {
                return null;
            }

            string document = null;
            int first = int.MaxValue;
            int last = 0;
            foreach (SequencePoint point in method.DebugInformation.SequencePoints)
            {
                if (point.IsHidden)
                {
                    continue;
                }

                document = document ?? point.Document.Url;
                first = Math.Min(first, point.StartLine);
                last = Math.Max(last, point.EndLine);
            }

            if (document == null || !File.Exists(document) || first > last)
            {
                return null;
            }

            string[] lines = File.ReadAllLines(document);
            if (last > lines.Length)
            {
                return null;
            }

            StringBuilder builder = new StringBuilder();
            for (int i = first - 1; i < last; i++)
            {
                builder.Append(lines[i].Replace("this.", "self.")).Append('\n');
            }

            //== 시퀀스 포인트는 여는 중괄호 줄부터 닫는 중괄호 줄까지입니다. 식 본문(=>)이면 중괄호로 감쌉니다.
            string body = builder.ToString();
            string trimmed = body.Trim();
            if (trimmed.StartsWith("=>", StringComparison.Ordinal))
            {
                body = "    {\n        return " + trimmed.Substring(2).Trim().TrimEnd(';') + ";\n    }\n";
            }
            else if (!trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                return null;
            }

            source = document + ":" + first + "-" + last;
            return body;
        }

        private static bool HasAttribute(ParameterDefinition parameter, string fullName)
        {
            for (int i = 0; i < parameter.CustomAttributes.Count; i++)
            {
                if (parameter.CustomAttributes[i].AttributeType.FullName == fullName)
                {
                    return true;
                }
            }

            return false;
        }

        private static string StripArity(string name)
        {
            int tick = name.LastIndexOf('`');
            return tick >= 0 ? name.Substring(0, tick) : name;
        }

        private static string Sanitize(string name)
        {
            StringBuilder builder = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
