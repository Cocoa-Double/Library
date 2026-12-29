using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    public static partial class HotfixPatchRewriter
    {
        #region Private Helpers - Entry

        private static void GenerateEntry(ModuleDefinition module, List<PatchBinding> bindings)
        {
            TypeDefinition entry = new TypeDefinition(string.Empty, HotfixNames.PatchEntryType,
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class, module.TypeSystem.Object);
            MethodDefinition apply = new MethodDefinition(HotfixNames.PatchEntryMethod, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Int32);
            entry.Methods.Add(apply);
            module.Types.Add(entry);
            ILProcessor il = apply.Body.GetILProcessor();

            MethodReference equality = new MethodReference("op_Equality", module.TypeSystem.Boolean, module.TypeSystem.String);
            equality.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            equality.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

            //== ① 모든 대상 어셈블리의 빌드 ID 를 먼저 확인합니다. 하나라도 다르면 아무것도 대입하지 않습니다.
            HashSet<AssemblyDefinition> checkedAssemblies = new HashSet<AssemblyDefinition>();
            for (int i = 0; i < bindings.Count; i++)
            {
                AssemblyDefinition baseAssembly = bindings[i].BaseAssembly;
                if (!checkedAssemblies.Add(baseAssembly))
                {
                    continue;
                }

                TypeDefinition slots = baseAssembly.MainModule.GetType(HotfixNames.SlotsType);
                FieldDefinition buildIdField = FindField(slots, HotfixNames.BuildIdField);
                MethodDefinition getter = null;
                for (int m = 0; m < slots.Methods.Count; m++)
                {
                    if (slots.Methods[m].Name == HotfixNames.BuildIdMethod)
                    {
                        getter = slots.Methods[m];
                    }
                }

                Instruction next = il.Create(OpCodes.Nop);
                il.Emit(OpCodes.Call, module.ImportReference(getter));
                il.Emit(OpCodes.Ldstr, buildIdField.Constant as string);
                il.Emit(OpCodes.Call, equality);
                il.Emit(OpCodes.Brtrue, next);
                il.Emit(OpCodes.Ldc_I4_M1);
                il.Emit(OpCodes.Ret);
                il.Append(next);
            }

            //== ② 슬롯마다 ldnull; ldftn 패치; newobj 델리게이트(object, native int); stsfld 슬롯.
            for (int i = 0; i < bindings.Count; i++)
            {
                FieldReference slot = module.ImportReference(bindings[i].Slot);
                MethodReference ctor = new MethodReference(".ctor", module.TypeSystem.Void, slot.FieldType) { HasThis = true };
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldftn, bindings[i].Patch);
                il.Emit(OpCodes.Newobj, ctor);
                il.Emit(OpCodes.Stsfld, slot);
            }

            il.Emit(OpCodes.Ldc_I4, bindings.Count);
            il.Emit(OpCodes.Ret);
        }

        //== 진입 메서드 전체가 생성기(GenerateEntry)가 만드는 순서 그대로인지 봅니다. 명령어 종류만 보는 검사(CheckEntryInstruction)로는
        //== ldstr·ldc 를 다른 자리에 끼워 넣은 DLL 을 막지 못하므로, 아래 모양 외에는 모두 거부합니다.
        //==   [call GetBuildId; ldstr; call string.op_Equality; brtrue → nop; ldc.i4.m1; ret; nop] * k
        //==   [ldnull; ldftn; newobj; stsfld] * n
        //==   ldc.i4 n; ret
        private static string CheckEntryShape(MethodDefinition apply)
        {
            if (!apply.HasBody || apply.Body.HasExceptionHandlers || apply.Body.HasVariables)
            {
                return "진입 메서드에 예외 처리나 지역 변수가 있습니다";
            }

            IList<Instruction> code = apply.Body.Instructions;
            int i = 0;
            while (i < code.Count && code[i].OpCode.Code == Code.Call)
            {
                if (i + 6 >= code.Count
                    || !(code[i].Operand is MethodReference getter) || getter.Name != HotfixNames.BuildIdMethod
                    || code[i + 1].OpCode.Code != Code.Ldstr
                    || code[i + 2].OpCode.Code != Code.Call || !(code[i + 2].Operand is MethodReference equality) || equality.Name != "op_Equality"
                    || (code[i + 3].OpCode.Code != Code.Brtrue && code[i + 3].OpCode.Code != Code.Brtrue_S) || code[i + 3].Operand != code[i + 6]
                    || code[i + 4].OpCode.Code != Code.Ldc_I4_M1
                    || code[i + 5].OpCode.Code != Code.Ret
                    || code[i + 6].OpCode.Code != Code.Nop)
                {
                    return "진입 메서드의 빌드 ID 확인 부분이 생성기 모양과 다릅니다";
                }

                i += 7;
            }

            int bound = 0;
            while (i < code.Count && code[i].OpCode.Code == Code.Ldnull)
            {
                if (i + 3 >= code.Count
                    || code[i + 1].OpCode.Code != Code.Ldftn
                    || code[i + 2].OpCode.Code != Code.Newobj
                    || code[i + 3].OpCode.Code != Code.Stsfld)
                {
                    return "진입 메서드의 슬롯 대입 부분이 생성기 모양(ldnull; ldftn; newobj; stsfld)과 다릅니다";
                }

                i += 4;
                bound++;
            }

            if (i + 2 != code.Count || !TryGetInt32(code[i], out int returned) || returned != bound || code[i + 1].OpCode.Code != Code.Ret)
            {
                return $"진입 메서드의 끝이 생성기 모양('ldc.i4 {bound}; ret' 로 끝남)과 다릅니다";
            }

            return null;
        }

        private static bool TryGetInt32(Instruction instruction, out int value)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Ldc_I4:
                    value = (int)instruction.Operand;
                    return true;
                case Code.Ldc_I4_S:
                    value = (sbyte)instruction.Operand;
                    return true;
                case Code.Ldc_I4_M1:
                    value = -1;
                    return true;
                case Code.Ldc_I4_0:
                case Code.Ldc_I4_1:
                case Code.Ldc_I4_2:
                case Code.Ldc_I4_3:
                case Code.Ldc_I4_4:
                case Code.Ldc_I4_5:
                case Code.Ldc_I4_6:
                case Code.Ldc_I4_7:
                case Code.Ldc_I4_8:
                    value = instruction.OpCode.Code - Code.Ldc_I4_0;
                    return true;
                default:
                    value = 0;
                    return false;
            }
        }

        //== 진입 메서드가 생성기가 만드는 모양만 담았는지 봅니다(명령어 종류). 순서는 CheckEntryShape 가 봅니다.
        private static string CheckEntryInstruction(Instruction instruction, ModuleDefinition module, IDictionary<string, AssemblyDefinition> bases)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Ldnull:
                case Code.Ret:
                case Code.Nop:
                case Code.Brtrue:
                case Code.Brtrue_S:
                case Code.Ldstr:
                case Code.Ldc_I4:
                case Code.Ldc_I4_S:
                case Code.Ldc_I4_M1:
                case Code.Ldc_I4_0:
                case Code.Ldc_I4_1:
                case Code.Ldc_I4_2:
                case Code.Ldc_I4_3:
                case Code.Ldc_I4_4:
                case Code.Ldc_I4_5:
                case Code.Ldc_I4_6:
                case Code.Ldc_I4_7:
                case Code.Ldc_I4_8:
                    return null;
                case Code.Ldftn:
                    return instruction.Operand is MethodReference target && IsInModule(target.DeclaringType, module) ? null : "진입 메서드가 패치 밖 메서드를 가리킵니다";
                case Code.Stsfld:
                    return instruction.Operand is FieldReference slot && slot.DeclaringType.Name == HotfixNames.SlotsType ? null : "진입 메서드가 슬롯이 아닌 필드에 씁니다";
                case Code.Newobj:
                {
                    //== 슬롯 델리게이트(Func/Action/Sig_N)의 (object, native int) 생성자만 허용합니다.
                    MethodReference ctor = instruction.Operand as MethodReference;
                    TypeDefinition created = ctor != null && ctor.Name == ".ctor" && ctor.Parameters.Count == 2 ? ResolveType(ctor.DeclaringType, bases) : null;
                    return created != null && created.BaseType != null && created.BaseType.FullName == "System.MulticastDelegate" ? null : "진입 메서드에 델리게이트가 아닌 객체 생성이 있습니다";
                }
                case Code.Call:
                {
                    MethodReference call = instruction.Operand as MethodReference;
                    bool allowed = call != null && ((call.Name == HotfixNames.BuildIdMethod && call.DeclaringType.Name == HotfixNames.SlotsType)
                                                    || (call.Name == "op_Equality" && call.DeclaringType.FullName == "System.String"));
                    return allowed ? null : "진입 메서드에 허용되지 않은 호출이 있습니다";
                }

                default:
                    return $"진입 메서드에 허용되지 않은 명령어 {instruction.OpCode} 가 있습니다";
            }
        }

        //== 진입 메서드의 "ldftn 패치; newobj 델리게이트; stsfld 슬롯" 이 짝이 맞는지 봅니다: 델리게이트 타입이 슬롯 필드 타입과 같고,
        //== 패치 메서드의 매개변수·반환 타입이 델리게이트 Invoke 와 같아야 합니다. 다르면 슬롯이 엉뚱한 시그니처의 메서드를 가리켜 호출 때 스택이 깨집니다.
        private static string CheckEntryBinding(Instruction ldftn, IDictionary<string, AssemblyDefinition> bases)
        {
            MethodReference target = ldftn.Operand as MethodReference;
            Instruction create = ldftn.Next;
            Instruction store = create?.Next;
            MethodReference ctor = create != null && create.OpCode.Code == Code.Newobj ? create.Operand as MethodReference : null;
            FieldReference slot = store != null && store.OpCode.Code == Code.Stsfld ? store.Operand as FieldReference : null;
            if (target == null || ctor == null || slot == null)
            {
                return "진입 메서드의 ldftn 뒤가 델리게이트 생성과 슬롯 대입이 아닙니다";
            }

            if (slot.FieldType.FullName != ctor.DeclaringType.FullName)
            {
                return $"진입 메서드의 델리게이트 {ctor.DeclaringType.FullName} 가 슬롯 타입 {slot.FieldType.FullName} 와 다릅니다";
            }

            TypeDefinition delegateType = ResolveType(ctor.DeclaringType, bases);
            MethodDefinition invoke = null;
            for (int i = 0; delegateType != null && i < delegateType.Methods.Count; i++)
            {
                if (delegateType.Methods[i].Name == "Invoke")
                {
                    invoke = delegateType.Methods[i];
                }
            }

            if (invoke == null)
            {
                return $"슬롯 델리게이트 {ctor.DeclaringType.FullName} 의 Invoke 를 찾지 못했습니다";
            }

            GenericInstanceType closed = ctor.DeclaringType as GenericInstanceType;
            if (invoke.Parameters.Count != target.Parameters.Count || target.HasThis)
            {
                return $"패치 메서드 {target.FullName} 의 인자 수가 슬롯 델리게이트와 다릅니다";
            }

            for (int i = 0; i < invoke.Parameters.Count; i++)
            {
                if (Substitute(invoke.Parameters[i].ParameterType, closed) != HotfixCecil.StripModifiersThroughByRef(target.Parameters[i].ParameterType).FullName)
                {
                    return $"패치 메서드 {target.FullName} 의 {i + 1} 번째 인자가 슬롯 델리게이트와 다릅니다";
                }
            }

            return Substitute(invoke.ReturnType, closed) == HotfixCecil.StripModifiersThroughByRef(target.ReturnType).FullName ? null : $"패치 메서드 {target.FullName} 의 반환 타입이 슬롯 델리게이트와 다릅니다";
        }

        //== 열린 델리게이트(Func`2 의 !0, !1)의 제네릭 매개변수를 닫힌 인자로 바꾼 전체 이름.
        private static string Substitute(TypeReference type, GenericInstanceType closed)
        {
            TypeReference stripped = HotfixCecil.StripModifiersThroughByRef(type);
            if (stripped is GenericParameter parameter && closed != null && parameter.Position < closed.GenericArguments.Count)
            {
                return HotfixCecil.StripModifiersThroughByRef(closed.GenericArguments[parameter.Position]).FullName;
            }

            if (stripped is ByReferenceType byReference)
            {
                return Substitute(byReference.ElementType, closed) + "&";
            }

            return stripped.FullName;
        }

        //== 진입 타입에서 ldftn 할 수 있게 패치 메서드와 바깥 타입을 엽니다.
        private static void OpenUp(MethodDefinition method)
        {
            method.Attributes = (method.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                TypeAttributes visibility = type.IsNested ? TypeAttributes.NestedPublic : TypeAttributes.Public;
                type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | visibility;
            }
        }

        #endregion
    }
}
