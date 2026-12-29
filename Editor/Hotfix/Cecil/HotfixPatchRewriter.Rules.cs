using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    public static partial class HotfixPatchRewriter
    {
        #region Rules - Forbidden API / Reflection / Unsafe / HybridCLR

        /// <summary>
        /// 명령어 하나가 패치에서 금지된 것인지. 금지면 이유, 아니면 null. 재작성 전후 모두 쓸 수 있습니다(서명 직전 검사).
        /// </summary>
        public static string CheckInstruction(Instruction instruction, ModuleDefinition patchModule, HotfixPatchRewriteOptions options)
        {
            return CheckInstruction(instruction, patchModule, options, null);
        }

        /// <summary>기준 빌드의 어셈블리를 이름으로 찾을 수 있게 넘기는 판(bases: 어셈블리 이름 → 정의).</summary>
        public static string CheckInstruction(Instruction instruction, ModuleDefinition patchModule, HotfixPatchRewriteOptions options, IDictionary<string, AssemblyDefinition> bases)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Calli:
                    return "calli(함수 포인터 호출)는 쓸 수 없습니다";
                case Code.Localloc:
                case Code.Cpblk:
                case Code.Initblk:
                    return $"포인터 메모리 명령어({instruction.OpCode.Name})는 쓸 수 없습니다";
            }

            if (!(instruction.Operand is MemberReference member))
            {
                return null;
            }

            bool allowed = IsAllowed(member, options);
            if (!allowed)
            {
                string forbidden = FindForbidden(member, options);
                if (forbidden != null)
                {
                    return $"금지 호출 '{forbidden}' ({member.FullName})";
                }
            }

            //== 참조에 나오는 모든 타입(제네릭 인자, 필드·반환·매개변수 타입)도 금지 규칙과 금지 이름으로 봅니다. 허용 멤버는 제네릭 인자만 봅니다.
            string typeProblem = CheckReferencedTypes(member, patchModule, options, allowed);
            if (typeProblem != null)
            {
                return typeProblem;
            }

            if (allowed)
            {
                return null;
            }

            if (member is FieldReference deniedField && !IsInModule(deniedField.DeclaringType, patchModule))
            {
                string deniedFieldName = FindDeniedName(deniedField.DeclaringType, deniedField.Name, options);
                if (deniedFieldName != null)
                {
                    return $"금지 이름 '{deniedFieldName}' 이 든 필드는 쓸 수 없습니다({deniedField.FullName})";
                }
            }

            if (member is FieldReference field && IsGeneratedHost(field.DeclaringType))
            {
                Code code = instruction.OpCode.Code;
                if (code == Code.Stsfld || code == Code.Stfld || code == Code.Ldsflda || code == Code.Ldflda)
                {
                    return $"주입기가 만든 슬롯·통로 필드에 쓸 수 없습니다({field.FullName})";
                }
            }

            if (member is MethodReference method && !IsInModule(method.DeclaringType, patchModule))
            {
                if (HasReflectionSignature(method))
                {
                    return $"System.Reflection 타입을 주고받는 호출은 쓸 수 없습니다({method.FullName})";
                }

                string denied = FindDeniedName(method.DeclaringType, method.Name, options);
                if (denied != null)
                {
                    return $"금지 이름 '{denied}' 이 든 멤버는 부를 수 없습니다({method.FullName})";
                }

                if (IsStringCoroutineCall(method))
                {
                    return $"이름 문자열로 코루틴을 시작·중지하는 호출은 쓸 수 없습니다({method.FullName})";
                }

                if (IsNameStringFactory(method))
                {
                    return $"이름 문자열로 타입·객체를 만드는 호출은 쓸 수 없습니다({method.FullName})";
                }

                //== 대상을 찾지 못하면(참조 어셈블리 없음, 위조된 참조) P/Invoke·InternalCall 여부를 알 수 없으므로 거부합니다.
                MethodDefinition resolved = ResolveMethod(method, bases);
                if (resolved == null)
                {
                    return $"호출 대상을 찾지 못했습니다(참조 어셈블리 확인)({method.FullName})";
                }

                if (resolved.IsPInvokeImpl)
                {
                    return $"네이티브 호출(P/Invoke) 메서드는 부를 수 없습니다({method.FullName})";
                }

                if (resolved.IsInternalCall && !IsEngineAssembly(resolved))
                {
                    return $"엔진·런타임 밖의 InternalCall 메서드는 부를 수 없습니다({method.FullName})";
                }
            }

            return null;
        }

        private static string FindForbidden(MemberReference member, HotfixPatchRewriteOptions options)
        {
            string text = member is TypeReference type ? type.GetElementType().FullName : (member.DeclaringType != null ? member.DeclaringType.GetElementType().FullName + "::" + member.Name : member.FullName);
            for (int i = 0; i < options.AllowedPrefixes.Count; i++)
            {
                if (text.StartsWith(options.AllowedPrefixes[i], StringComparison.Ordinal))
                {
                    return null;
                }
            }

            for (int i = 0; i < options.ForbiddenMembers.Count; i++)
            {
                if (text == options.ForbiddenMembers[i])
                {
                    return options.ForbiddenMembers[i];
                }
            }

            for (int i = 0; i < options.ForbiddenPrefixes.Count; i++)
            {
                if (!string.IsNullOrEmpty(options.ForbiddenPrefixes[i]) && text.StartsWith(options.ForbiddenPrefixes[i], StringComparison.Ordinal))
                {
                    return options.ForbiddenPrefixes[i];
                }
            }

            return null;
        }

        //== 금지 이름(결제·인증)을 멤버 이름과, 선언 타입부터 바깥 타입까지 사슬의 모든 이름에서 찾습니다(PurchaseManager.Flow.Charge 처럼 바깥 타입에만 든 이름 포함).
        //== 네임스페이스는 보지 않습니다(Game.PaymentUi.ShopView 처럼 네임스페이스에만 든 이름으로 과하게 막지 않게). memberName 이 null 이면 타입 사슬만 봅니다.
        private static string FindDeniedName(TypeReference declaringType, string memberName, HotfixPatchRewriteOptions options)
        {
            if (options.DeniedNamePatterns == null || options.DeniedNamePatterns.Count == 0)
            {
                return null;
            }

            if (memberName != null && HotfixInjectionOptions.ContainsPattern(memberName, options.DeniedNamePatterns, out string matched))
            {
                return matched;
            }

            for (TypeReference current = declaringType?.GetElementType(); current != null; current = current.DeclaringType)
            {
                if (HotfixInjectionOptions.ContainsPattern(current.Name, options.DeniedNamePatterns, out matched))
                {
                    return matched;
                }
            }

            return null;
        }

        //== 멤버 참조에 나오는 타입을 모두 모아 검사합니다. allowedMember 면(허용 목록의 멤버) 선언 타입·시그니처는 건너뛰고 제네릭 인자만 봅니다.
        private static string CheckReferencedTypes(MemberReference member, ModuleDefinition patchModule, HotfixPatchRewriteOptions options, bool allowedMember)
        {
            List<TypeReference> types = new List<TypeReference>();
            if (member is TypeReference type)
            {
                types.Add(type);
            }
            else if (member is FieldReference field)
            {
                AddReferenceTypes(types, field.DeclaringType, allowedMember);
                if (!allowedMember)
                {
                    types.Add(field.FieldType);
                }
            }
            else if (member is MethodReference method)
            {
                AddReferenceTypes(types, method.DeclaringType, allowedMember);
                if (method is GenericInstanceMethod genericMethod)
                {
                    types.AddRange(genericMethod.GenericArguments);
                }

                if (!allowedMember)
                {
                    types.Add(method.ReturnType);
                    for (int i = 0; i < method.Parameters.Count; i++)
                    {
                        types.Add(method.Parameters[i].ParameterType);
                    }
                }
            }

            for (int i = 0; i < types.Count; i++)
            {
                string problem = CheckTypeRules(types[i], patchModule, options, 0);
                if (problem != null)
                {
                    return problem + $" ({member.FullName})";
                }
            }

            return null;
        }

        private static void AddReferenceTypes(List<TypeReference> types, TypeReference declaringType, bool genericArgumentsOnly)
        {
            if (declaringType == null)
            {
                return;
            }

            if (!genericArgumentsOnly)
            {
                types.Add(declaringType);
                return;
            }

            if (declaringType is GenericInstanceType generic)
            {
                types.AddRange(generic.GenericArguments);
            }
        }

        //== 타입 하나를 배열·ref·포인터·수식자를 벗기고 제네릭 인자까지 내려가며 봅니다. 패치 자신의 타입과 제네릭 매개변수는 건너뜁니다.
        private static string CheckTypeRules(TypeReference type, ModuleDefinition patchModule, HotfixPatchRewriteOptions options, int depth)
        {
            if (type == null)
            {
                return null;
            }

            //== 너무 깊게 중첩된 제네릭 인자는 끝까지 보지 못하므로 통과시키지 않고 거부합니다(fail-closed).
            if (depth > 16)
            {
                return $"제네릭 인자가 너무 깊게 중첩된 타입 {type.FullName}(16 단계 초과)";
            }

            TypeReference current = type;
            while (current is TypeSpecification specification)
            {
                if (current is GenericInstanceType generic)
                {
                    for (int i = 0; i < generic.GenericArguments.Count; i++)
                    {
                        string inner = CheckTypeRules(generic.GenericArguments[i], patchModule, options, depth + 1);
                        if (inner != null)
                        {
                            return inner;
                        }
                    }
                }

                current = specification.ElementType;
            }

            if (current is GenericParameter || IsInModule(current, patchModule))
            {
                return null;
            }

            string forbidden = FindForbidden(current, options);
            if (forbidden != null)
            {
                return $"금지 타입 '{forbidden}' 을 쓸 수 없습니다(타입 {current.FullName})";
            }

            string denied = FindDeniedName(current, null, options);
            return denied != null ? $"금지 이름 '{denied}' 이 든 타입은 쓸 수 없습니다(타입 {current.FullName})" : null;
        }

        //== 패치 타입 자체가 쓰는 타입: 바탕 타입, 필드 타입, 메서드의 반환·매개변수·지역 변수 타입. 명령어에 나오지 않는 금지 타입(지역 변수로만 쓰는 경우 등)을 잡습니다.
        private static void CheckDefinitionTypes(TypeDefinition type, HotfixPatchRewriteOptions options, List<string> errors)
        {
            ModuleDefinition module = type.Module;
            string problem = type.BaseType != null ? CheckTypeRules(type.BaseType, module, options, 0) : null;
            if (problem != null)
            {
                errors.Add(problem + $" — 바탕 타입({type.FullName})");
            }

            for (int i = 0; i < type.Fields.Count; i++)
            {
                problem = CheckTypeRules(type.Fields[i].FieldType, module, options, 0);
                if (problem != null)
                {
                    errors.Add(problem + $" — 필드 {type.Fields[i].FullName}");
                }
            }

            for (int m = 0; m < type.Methods.Count; m++)
            {
                MethodDefinition method = type.Methods[m];
                problem = CheckTypeRules(method.ReturnType, module, options, 0);
                for (int i = 0; problem == null && i < method.Parameters.Count; i++)
                {
                    problem = CheckTypeRules(method.Parameters[i].ParameterType, module, options, 0);
                }

                for (int i = 0; problem == null && method.HasBody && i < method.Body.Variables.Count; i++)
                {
                    problem = CheckTypeRules(method.Body.Variables[i].VariableType, module, options, 0);
                }

                if (problem != null)
                {
                    errors.Add(problem + $" — 시그니처·지역 변수 {method.FullName}");
                }
            }
        }

        //== 이름 문자열로 타입을 찾아 객체·컴포넌트를 만드는 Unity API(ScriptableObject.CreateInstance(string), AddComponent(string)). 금지 타입 검사를 문자열로 우회할 수 있습니다.
        private static bool IsNameStringFactory(MethodReference method)
        {
            string declaring = method.DeclaringType.GetElementType().FullName;
            bool factory = (method.Name == "CreateInstance" && declaring == "UnityEngine.ScriptableObject")
                           || (method.Name == "AddComponent" && (declaring == "UnityEngine.GameObject" || declaring == "UnityEngine.Component"));
            if (!factory)
            {
                return false;
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                if (method.Parameters[i].ParameterType.FullName == "System.String")
                {
                    return true;
                }
            }

            return false;
        }

        //== 반환·인자 타입에 System.Reflection 의 타입(MethodInfo, Assembly …)이 있으면 리플렉션 객체를 주고받는 호출입니다(금지 접두사를 피한 우회 방지).
        private static bool HasReflectionSignature(MethodReference method)
        {
            if (IsReflectionType(method.ReturnType))
            {
                return true;
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                if (IsReflectionType(method.Parameters[i].ParameterType))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsReflectionType(TypeReference type)
        {
            for (TypeReference current = type; current != null; current = current is TypeSpecification specification ? specification.ElementType : null)
            {
                if (current is GenericInstanceType generic)
                {
                    for (int i = 0; i < generic.GenericArguments.Count; i++)
                    {
                        if (IsReflectionType(generic.GenericArguments[i]))
                        {
                            return true;
                        }
                    }
                }

                if (!(current is TypeSpecification) && !(current is GenericParameter))
                {
                    TypeReference outer = current;
                    while (outer.DeclaringType != null)
                    {
                        outer = outer.DeclaringType;
                    }

                    string ns = outer.Namespace ?? string.Empty;
                    if (ns == "System.Reflection" || ns.StartsWith("System.Reflection.", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsGeneratedHost(TypeReference type)
        {
            for (TypeReference current = type; current != null; current = current.DeclaringType)
            {
                if (current.Name == HotfixNames.SlotsType || current.Name == HotfixNames.AccessType)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsInModule(TypeReference type, ModuleDefinition module)
        {
            TypeReference element = type.GetElementType();
            while (element.DeclaringType != null)
            {
                element = element.DeclaringType;
            }

            return element.Scope == module || (element.Scope is ModuleDefinition other && other == module);
        }

        //== InternalCall 은 엔진·런타임 어셈블리(UnityEngine*, mscorlib, netstandard, System*)의 것만 허용합니다(Mathf, Debug.Log 같은 일반 API). 네임스페이스는 흉내 낼 수 있어 어셈블리로 봅니다.
        private static bool IsEngineAssembly(MethodDefinition method)
        {
            string name = method.Module?.Assembly?.Name?.Name ?? string.Empty;
            return name == "mscorlib" || name == "netstandard" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("UnityEngine", StringComparison.Ordinal);
        }

        private static bool IsAllowed(MemberReference member, HotfixPatchRewriteOptions options)
        {
            string text = member is TypeReference type ? type.GetElementType().FullName : (member.DeclaringType != null ? member.DeclaringType.GetElementType().FullName + "::" + member.Name : member.FullName);
            for (int i = 0; i < options.AllowedPrefixes.Count; i++)
            {
                if (!string.IsNullOrEmpty(options.AllowedPrefixes[i]) && text.StartsWith(options.AllowedPrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        //== MonoBehaviour.StartCoroutine(string)·StopCoroutine(string): 이름 문자열로 메서드를 찾아 부릅니다(IEnumerator 판은 허용).
        private static bool IsStringCoroutineCall(MethodReference method)
        {
            if (method.Name != "StartCoroutine" && method.Name != "StopCoroutine")
            {
                return false;
            }

            return method.DeclaringType.GetElementType().FullName == "UnityEngine.MonoBehaviour" && method.Parameters.Count > 0
                   && method.Parameters[0].ParameterType.FullName == "System.String";
        }

        //== 포인터를 쓰는 메서드(unsafe 코드)를 거부합니다. 포인터·pinned 지역 변수, 포인터 인자·반환이 있으면 ldind/stind·포인터 산술로 임의 메모리에 닿을 수 있습니다.
        private static string CheckUnsafe(MethodDefinition method)
        {
            if (IsPointerLike(method.ReturnType))
            {
                return $"포인터를 돌려주는 메서드는 쓸 수 없습니다: {method.FullName}";
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                if (IsPointerLike(method.Parameters[i].ParameterType))
                {
                    return $"포인터 인자가 있는 메서드는 쓸 수 없습니다: {method.FullName}";
                }
            }

            for (int i = 0; method.HasBody && i < method.Body.Variables.Count; i++)
            {
                TypeReference variable = method.Body.Variables[i].VariableType;
                if (variable.IsPinned || IsPointerLike(variable))
                {
                    return $"포인터·고정(fixed) 지역 변수는 쓸 수 없습니다: {method.FullName}";
                }
            }

            return null;
        }

        private static bool IsPointerLike(TypeReference type)
        {
            for (TypeReference current = type; current != null; current = current is TypeSpecification specification ? specification.ElementType : null)
            {
                if (current.IsPointer || current.IsFunctionPointer || current.IsPinned)
                {
                    return true;
                }
            }

            return false;
        }

        //== IL2CPP + HybridCLR: 기준 빌드의 public 이 아닌 비제네릭 메서드·생성자를 직접 부르면 거부합니다(통로 M_/N_ 은 public 이라 통과, 제네릭은 브리지 대상이라 통과).
        private static string CheckHybridClrCall(Instruction instruction, Dictionary<string, AssemblyDefinition> bases)
        {
            if (!(instruction.Operand is MethodReference reference) || reference.DeclaringType == null || !TryResolveBase(reference.DeclaringType, bases, out TypeDefinition declaring, out _))
            {
                return null;
            }

            MethodDefinition method = FindMethod(declaring, reference);
            return method != null && !HotfixAccessRules.IsDirectlyCallable(method, true)
                ? $"IL2CPP + HybridCLR 기준 빌드에서 public 이 아닌 비제네릭 메서드 {method.FullName} 를 직접 부릅니다(HybridCLR 브리지 없음 — 패치 빌더가 통로로 바꿔야 함)"
                : null;
        }

        #endregion
    }
}
