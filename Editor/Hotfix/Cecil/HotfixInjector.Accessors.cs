using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    public sealed partial class HotfixInjector
    {
        #region Private Helpers - Accessors

        //== 통로는 그 멤버를 선언한 타입 안의 중첩 클래스 T/__HotfixAccess(internal)에 둡니다. private 은 같은 어셈블리라도 선언 타입(과 그 중첩 타입) 밖에서는
        //== 접근할 수 없어(FieldAccessException), 어셈블리 전역 클래스에 두면 동작하지 않기 때문입니다. 패치는 InternalsVisibleTo 로 이 internal 중첩 클래스를 부릅니다.
        //== private 중첩 타입 T 의 통로는 패치에서 보이지 않으므로, 바깥 타입 V 의 V/__HotfixAccess 에 같은 모양의 전달 메서드를 하나 더 둡니다(V 안에서는 T 가 보임).
        //== 그보다 깊게 숨은 타입(private 안의 private)은 통로를 만들지 않습니다.
        private int GenerateAccessors(HashSet<TypeDefinition> owners, HotfixMapAssembly map)
        {
            //== 범위가 None 이면 원본 복사본(__orig) 통로만 만듭니다.
            bool originalCopiesOnly = _options.AccessorScope == HotfixAccessorScope.None;

            //== 소유 타입의 중첩 타입(private 중첩 클래스 등)도 패치가 쓰는 경우가 많아 함께 엽니다. 컴파일러 생성·제네릭 중첩 타입, 열거형·델리게이트(통로로 열 멤버가 없음)는 뺍니다.
            HashSet<TypeDefinition> withNested = new HashSet<TypeDefinition>(owners);
            Stack<TypeDefinition> pending = new Stack<TypeDefinition>(owners);
            while (pending.Count > 0)
            {
                TypeDefinition current = pending.Pop();
                for (int i = 0; i < current.NestedTypes.Count; i++)
                {
                    TypeDefinition nested = current.NestedTypes[i];
                    if (!nested.HasGenericParameters && !nested.IsEnum && !IsDelegateType(nested) && !HotfixTargetSelector.IsCompilerGeneratedType(nested)
                        && nested.Name != HotfixNames.AccessType && withNested.Add(nested))
                    {
                        pending.Push(nested);
                    }
                }
            }

            List<TypeDefinition> ordered = new List<TypeDefinition>(withNested);
            ordered.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            Dictionary<TypeDefinition, TypeDefinition> hosts = new Dictionary<TypeDefinition, TypeDefinition>();
            int bytes = 0;
            int counter = 0;

            for (int t = 0; t < ordered.Count; t++)
            {
                TypeDefinition type = ordered[t];
                bool typeHidden = !HotfixAccessRules.IsTypeVisibleToFriend(type);
                TypeDefinition visible = type;
                if (typeHidden)
                {
                    visible = type.DeclaringType != null && HotfixAccessRules.IsTypeVisibleToFriend(type.DeclaringType) ? type.DeclaringType : null;
                    if (visible == null)
                    {
                        continue;
                    }
                }

                //== 메서드·생성자 통로는 범위가 FieldsAndMethods 이거나, Auto 에서 타입(또는 바깥 타입)에 [Hotfixable] 이 붙은 경우만 만듭니다.
                bool allowMethods = _options.AccessorScope == HotfixAccessorScope.FieldsAndMethods
                                    || (_options.AccessorScope == HotfixAccessorScope.Auto && HotfixTargetSelector.IsTypeMarked(type));
                TypeReference selfType = type.IsValueType ? (TypeReference)new ByReferenceType(type) : type;
                for (int i = 0; !originalCopiesOnly && i < type.Fields.Count; i++)
                {
                    FieldDefinition field = type.Fields[i];
                    if (field.IsLiteral || field.Name.IndexOf('<') >= 0 || (!typeHidden && HotfixAccessRules.IsMemberVisibleToFriend(field)) || !IsAccessorSafe(field.FieldType))
                    {
                        continue;
                    }

                    if (HotfixTargetSelector.AccessorExclusion(field, type, _options) != null)
                    {
                        _stats.AccessorsSkipped++;
                        continue;
                    }

                    //== readonly 필드는 값을 돌려주는 getter(R_)만 엽니다. ref 를 돌려주면 패치가 readonly 를 깨고 쓸 수 있습니다.
                    bool readOnly = field.IsInitOnly;
                    MethodDefinition accessor = NewAccessor((readOnly ? "R_" : "F_") + counter++, readOnly ? field.FieldType : new ByReferenceType(HotfixCecil.StripModifiers(field.FieldType)));
                    ILProcessor il = accessor.Body.GetILProcessor();
                    if (field.IsStatic)
                    {
                        il.Emit(readOnly ? OpCodes.Ldsfld : OpCodes.Ldsflda, field);
                    }
                    else
                    {
                        accessor.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, selfType));
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(readOnly ? OpCodes.Ldfld : OpCodes.Ldflda, field);
                    }

                    il.Emit(OpCodes.Ret);
                    bytes += HotfixIl.CodeSize(accessor.Body) + Publish(accessor, type, visible, hosts, map, readOnly ? "field-readonly" : "field", field.FullName);
                }

                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    //== HybridCLR 빌드는 public 이 아닌 비제네릭 메서드(internal 계열)도 통로로 엽니다(브리지가 public·제네릭 메서드에만 생김). Mono 빌드는 친구에게 보이면 직접 부릅니다.
                    bool directlyCallable = HotfixAccessRules.IsDirectlyCallable(method, _options.HybridClr);
                    if (method.HasGenericParameters || method.Name.IndexOf('<') >= 0 || (method.IsConstructor && method.IsStatic)
                        || (!typeHidden && directlyCallable) || (method.IsAbstract && !method.IsVirtual))
                    {
                        continue;
                    }

                    if (method.IsConstructor && type.IsAbstract)
                    {
                        continue;
                    }

                    //== 주입기가 만든 원본 사본(__orig)은 범위·[NoHotfix] 와 상관없이 통로(M_)를 만듭니다. 원래 메서드가 이미 주입 대상으로 골라졌고,
                    //== 패치가 self.Foo__orig(...) 로 원래 동작을 부르는 유일한 길이기 때문입니다(재작성기가 이 호출을 통로로 바꿈).
                    bool originalCopy = method.Name.EndsWith(HotfixNames.OriginalSuffix, StringComparison.Ordinal) && HasPreserve(method);
                    if (originalCopiesOnly && !originalCopy)
                    {
                        continue;
                    }

                    if (!IsAccessorSafe(method.ReturnType) || method.ReturnType.IsByReference || method.CallingConvention == MethodCallingConvention.VarArg)
                    {
                        continue;
                    }

                    bool unsafeParameter = false;
                    for (int p = 0; p < method.Parameters.Count; p++)
                    {
                        TypeReference parameterType = method.Parameters[p].ParameterType;
                        unsafeParameter |= !IsAccessorSafe(parameterType.IsByReference ? ((ByReferenceType)parameterType).ElementType : parameterType);
                    }

                    if (unsafeParameter)
                    {
                        continue;
                    }

                    if (!originalCopy && (!allowMethods || HotfixTargetSelector.AccessorExclusion(method, type, _options) != null))
                    {
                        _stats.AccessorsSkipped++;
                        continue;
                    }

                    bool isCtor = method.IsConstructor;
                    MethodDefinition accessor = NewAccessor((isCtor ? "N_" : "M_") + counter++, isCtor ? type : method.ReturnType);
                    ILProcessor il = accessor.Body.GetILProcessor();
                    if (method.HasThis && !isCtor)
                    {
                        accessor.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, selfType));
                        il.Emit(OpCodes.Ldarg_0);
                    }

                    for (int p = 0; p < method.Parameters.Count; p++)
                    {
                        ParameterDefinition source = method.Parameters[p];
                        ParameterDefinition copy = new ParameterDefinition(source.Name, source.Attributes & (ParameterAttributes.In | ParameterAttributes.Out), source.ParameterType);
                        accessor.Parameters.Add(copy);
                        il.Emit(OpCodes.Ldarg, copy);
                    }

                    if (isCtor)
                    {
                        il.Emit(OpCodes.Newobj, method);
                    }
                    else
                    {
                        //== 참조 타입의 인스턴스 메서드는 언제나 callvirt 입니다. 가상 메서드는 패치에서 self.Foo() 를 부른 것과 같은 가상 호출이 되고,
                        //== 비가상 메서드도 callvirt 의 null 검사가 남아 패치의 self.Foo() (C# 은 callvirt 로 컴파일)처럼 null 이면 NullReferenceException 이 납니다.
                        //== 구조체(ref self)와 정적 메서드는 call 입니다.
                        il.Emit(method.HasThis && !type.IsValueType ? OpCodes.Callvirt : OpCodes.Call, method);
                    }

                    il.Emit(OpCodes.Ret);
                    HotfixIl.Optimize(accessor.Body);
                    bytes += HotfixIl.CodeSize(accessor.Body) + Publish(accessor, type, visible, hosts, map, isCtor ? "ctor" : "method", method.FullName);
                }
            }

            return bytes;
        }

        //== 통로를 선언 타입의 통로 클래스에 넣고 hotfix-map 에 적습니다. 선언 타입이 숨어 있으면 보이는 바깥 타입에 전달 메서드를 더해 그쪽을 적습니다. 더한 바이트(전달 메서드)를 돌려줍니다.
        private int Publish(MethodDefinition accessor, TypeDefinition owner, TypeDefinition visible, Dictionary<TypeDefinition, TypeDefinition> hosts,
                            HotfixMapAssembly map, string kind, string member)
        {
            TypeDefinition host = GetAccessHost(owner, hosts);
            host.Methods.Add(accessor);
            _stats.Accessors++;
            if (visible == owner)
            {
                map.accessors.Add(new HotfixMapAccessor { kind = kind, member = member, host = host.FullName, accessor = accessor.Name });
                return 0;
            }

            MethodDefinition forwarder = NewAccessor(accessor.Name, accessor.ReturnType);
            ILProcessor il = forwarder.Body.GetILProcessor();
            for (int i = 0; i < accessor.Parameters.Count; i++)
            {
                ParameterDefinition copy = new ParameterDefinition(accessor.Parameters[i].Name, accessor.Parameters[i].Attributes, accessor.Parameters[i].ParameterType);
                forwarder.Parameters.Add(copy);
                il.Emit(OpCodes.Ldarg, copy);
            }

            il.Emit(OpCodes.Call, accessor);
            il.Emit(OpCodes.Ret);
            HotfixIl.Optimize(forwarder.Body);
            TypeDefinition visibleHost = GetAccessHost(visible, hosts);
            visibleHost.Methods.Add(forwarder);
            _stats.Forwarders++;
            map.accessors.Add(new HotfixMapAccessor { kind = kind, member = member, host = visibleHost.FullName, accessor = forwarder.Name });
            return HotfixIl.CodeSize(forwarder.Body);
        }

        private TypeDefinition GetAccessHost(TypeDefinition owner, Dictionary<TypeDefinition, TypeDefinition> hosts)
        {
            if (hosts.TryGetValue(owner, out TypeDefinition host))
            {
                return host;
            }

            host = new TypeDefinition(string.Empty, HotfixNames.AccessType,
                TypeAttributes.NestedAssembly | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                _module.TypeSystem.Object);
            AddPreserve(host);
            owner.NestedTypes.Add(host);
            hosts.Add(owner, host);
            _stats.AddedTypes++;
            return host;
        }

        //== 통로와 전달 메서드는 한 줄짜리라 AggressiveInlining 을 붙여 IL2CPP·JIT 가 호출 자리에 펼치게 합니다(패치 쪽 호출 비용과 C++ 함수 수를 줄임).
        private MethodDefinition NewAccessor(string name, TypeReference returnType)
        {
            MethodDefinition accessor = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, returnType)
            {
                ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.AggressiveInlining
            };
            AddPreserve(accessor);
            return accessor;
        }

        private static bool IsDelegateType(TypeDefinition type)
        {
            string baseName = type.BaseType?.FullName;
            return baseName == "System.MulticastDelegate" || baseName == "System.Delegate";
        }

        private static bool HasPreserve(MethodDefinition method)
        {
            for (int i = 0; i < method.CustomAttributes.Count; i++)
            {
                TypeReference type = method.CustomAttributes[i].AttributeType;
                if (type.Name == PreserveName && type.Namespace == GeneratedNamespace)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsAccessorSafe(TypeReference type)
        {
            for (TypeReference current = type; current != null;)
            {
                if (current.IsPointer || current.IsFunctionPointer || current.IsPinned || current.MetadataType == MetadataType.TypedByReference)
                {
                    return false;
                }

                if (current is GenericInstanceType generic)
                {
                    for (int i = 0; i < generic.GenericArguments.Count; i++)
                    {
                        if (!IsAccessorSafe(generic.GenericArguments[i]))
                        {
                            return false;
                        }
                    }
                }

                if (current is GenericParameter)
                {
                    return false;
                }

                current = current is TypeSpecification specification ? specification.ElementType : null;
            }

            return true;
        }

        #endregion
    }
}
