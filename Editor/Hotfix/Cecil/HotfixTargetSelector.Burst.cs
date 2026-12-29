using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cocoa.Lib.Editor.Hotfix
{
    public static partial class HotfixTargetSelector
    {
        #region Internal API - Burst

        //== [BurstCompile] 타입·메서드에서 시작해 같은 모듈 안의 호출 대상을 따라가며(전이적으로) 모읍니다. 주입에서 빼는 데 씁니다.
        //== 직접 호출 외에, 도달한 본문이 쓰는 같은 모듈의 값 타입(제네릭 인자, newobj·initobj·box·constrained 등의 피연산자, 지역 변수·매개변수 타입)에서는
        //== Burst 가 제네릭·constrained 호출로 닿을 수 있는 메서드만 넣습니다: 인터페이스 구현(명시적 구현 포함), Equals·GetHashCode·CompareTo, 연산자(op_*).
        //== Burst 는 Sort<T, TComparer>(cmp) 처럼 제네릭으로 넘긴 구조체의 이런 메서드를 함께 컴파일하기 때문입니다. 그 밖의 메서드(관리 클래스를 받는 ApplyTo,
        //== 관리 문자열을 만드는 ToString 등)는 실제 call·callvirt·newobj 로 도달할 때만 넣습니다. 넣은 메서드의 본문도 같은 규칙으로 따라갑니다.
        //== 다른 어셈블리의 메서드는 이 어셈블리 주입과 상관없어 따라가지 않습니다(그 어셈블리의 헬퍼가 다시 이 어셈블리를 부르는 경우는 범위 밖).
        internal static HashSet<MethodDefinition> FindBurstCallees(ModuleDefinition module)
        {
            HashSet<MethodDefinition> reached = new HashSet<MethodDefinition>();
            HashSet<TypeDefinition> valueTypes = new HashSet<TypeDefinition>();
            Stack<MethodDefinition> pending = new Stack<MethodDefinition>();
            foreach (TypeDefinition type in AllTypes(module))
            {
                bool burstType = HasAttributeNamedOnTypeChain(type, "BurstCompileAttribute");
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    if (burstType || HasAttributeNamed(method.CustomAttributes, "BurstCompileAttribute"))
                    {
                        pending.Push(method);
                    }
                }
            }

            HashSet<MethodDefinition> roots = new HashSet<MethodDefinition>(pending);
            while (pending.Count > 0)
            {
                MethodDefinition method = pending.Pop();
                if (!method.HasBody)
                {
                    continue;
                }

                List<TypeReference> used = new List<TypeReference>();
                for (int i = 0; i < method.Body.Variables.Count; i++)
                {
                    used.Add(method.Body.Variables[i].VariableType);
                }

                for (int i = 0; i < method.Parameters.Count; i++)
                {
                    used.Add(method.Parameters[i].ParameterType);
                }

                for (int i = 0; i < method.Body.Instructions.Count; i++)
                {
                    object operand = method.Body.Instructions[i].Operand;
                    if (operand is TypeReference typeOperand)
                    {
                        //== initobj, box, constrained., ldobj, stobj, newarr 등.
                        used.Add(typeOperand);
                        continue;
                    }

                    if (operand is FieldReference fieldOperand)
                    {
                        used.Add(fieldOperand.DeclaringType);
                        continue;
                    }

                    MethodReference target = operand as MethodReference;
                    if (target == null)
                    {
                        continue;
                    }

                    used.Add(target.DeclaringType);
                    if (target is GenericInstanceMethod genericMethod)
                    {
                        used.AddRange(genericMethod.GenericArguments);
                    }

                    MethodDefinition definition = ResolveInModule(target, module);
                    if (definition != null && !roots.Contains(definition) && reached.Add(definition))
                    {
                        pending.Push(definition);
                    }
                }

                for (int i = 0; i < used.Count; i++)
                {
                    AddValueTypeMethods(used[i], module, valueTypes, roots, reached, pending, 0);
                }
            }

            return reached;
        }

        //== 타입(제네릭 인자·배열·byref 안쪽까지)에 든 같은 모듈 값 타입에서 Burst 가 제네릭으로 닿을 수 있는 메서드(IsGenericReachable)를 도달로 넣습니다.
        private static void AddValueTypeMethods(TypeReference type, ModuleDefinition module, HashSet<TypeDefinition> valueTypes, HashSet<MethodDefinition> roots,
                                                HashSet<MethodDefinition> reached, Stack<MethodDefinition> pending, int depth)
        {
            if (type == null || depth > 16)
            {
                return;
            }

            if (type is GenericInstanceType instance)
            {
                for (int i = 0; i < instance.GenericArguments.Count; i++)
                {
                    AddValueTypeMethods(instance.GenericArguments[i], module, valueTypes, roots, reached, pending, depth + 1);
                }
            }

            if (type is TypeSpecification specification && !(type is GenericInstanceType))
            {
                AddValueTypeMethods(specification.ElementType, module, valueTypes, roots, reached, pending, depth + 1);
                return;
            }

            if (type is GenericParameter)
            {
                return;
            }

            TypeReference element = type.GetElementType();
            TypeDefinition definition = element as TypeDefinition;
            if (definition == null)
            {
                IMetadataScope scope = element.Scope;
                if (!(scope is ModuleDefinition owner) || owner != module)
                {
                    return;
                }

                try
                {
                    definition = element.Resolve();
                }
                catch (Exception)
                {
                    return;
                }
            }

            if (definition == null || definition.Module != module || !definition.IsValueType || definition.IsEnum || !valueTypes.Add(definition))
            {
                return;
            }

            for (int i = 0; i < definition.Methods.Count; i++)
            {
                MethodDefinition method = definition.Methods[i];
                if (IsGenericReachable(method) && !roots.Contains(method) && reached.Add(method))
                {
                    pending.Push(method);
                }
            }
        }

        //== 제네릭 인자로 넘긴 구조체에서 Burst 가 이름을 모르고도 부를 수 있는 메서드인지: 인터페이스 구현(명시적·암시적), Equals·GetHashCode·CompareTo, 연산자.
        //== ToString 은 관리 문자열을 만들어 Burst 가 컴파일할 수 없으므로 실제 호출로 도달할 때만 셉니다.
        private static bool IsGenericReachable(MethodDefinition method)
        {
            if (method.IsStatic)
            {
                return method.IsSpecialName && method.Name.StartsWith("op_", StringComparison.Ordinal);
            }

            if (method.IsConstructor || !method.IsVirtual)
            {
                return false;
            }

            if (method.HasOverrides)
            {
                return true;
            }

            if (method.Name == "Equals" || method.Name == "GetHashCode" || method.Name == "CompareTo")
            {
                return true;
            }

            //== 암시적 인터페이스 구현: 타입이 구현한 인터페이스에 같은 이름·인자 수의 메서드가 있으면.
            TypeDefinition type = method.DeclaringType;
            for (int i = 0; i < type.Interfaces.Count; i++)
            {
                TypeDefinition contract;
                try
                {
                    contract = type.Interfaces[i].InterfaceType.Resolve();
                }
                catch (Exception)
                {
                    contract = null;
                }

                if (contract == null)
                {
                    //== 인터페이스를 찾지 못하면 닫힌 쪽(Burst 가 부를 수 있음)으로 봅니다.
                    return method.Name != "ToString";
                }

                for (int m = 0; m < contract.Methods.Count; m++)
                {
                    if (contract.Methods[m].Name == method.Name && contract.Methods[m].Parameters.Count == method.Parameters.Count)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        //== 같은 모듈의 메서드 정의만 찾습니다(다른 어셈블리는 이 어셈블리의 주입과 상관없음). 제네릭 인스턴스는 원래 정의로.
        private static MethodDefinition ResolveInModule(MethodReference reference, ModuleDefinition module)
        {
            MethodReference element = reference.GetElementMethod();
            if (element is MethodDefinition definition)
            {
                return definition.Module == module ? definition : null;
            }

            TypeReference declaring = element.DeclaringType?.GetElementType();
            if (declaring == null || !(declaring.Scope is ModuleDefinition scope) || scope != module)
            {
                return null;
            }

            try
            {
                MethodDefinition resolved = element.Resolve();
                return resolved != null && resolved.Module == module ? resolved : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion
    }
}
