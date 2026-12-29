using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    public sealed partial class HotfixInjector
    {
        #region Private Helpers - Clone / Attributes

        //== 본문을 그대로 복사한 private 메서드를 만듭니다(Foo__orig). 분기 대상, 지역 변수, 인자, 예외 블록을 새 객체로 바꿔 끼웁니다.
        private static MethodDefinition CloneMethod(MethodDefinition source, string name)
        {
            MethodAttributes attributes = (source.Attributes & ~(MethodAttributes.MemberAccessMask | MethodAttributes.Virtual | MethodAttributes.Abstract
                                                                 | MethodAttributes.NewSlot | MethodAttributes.Final | MethodAttributes.SpecialName
                                                                 | MethodAttributes.RTSpecialName | MethodAttributes.CheckAccessOnOverride))
                                         | MethodAttributes.Private | MethodAttributes.HideBySig;
            MethodDefinition copy = new MethodDefinition(name, attributes, source.ReturnType) { ImplAttributes = source.ImplAttributes };
            for (int i = 0; i < source.Parameters.Count; i++)
            {
                ParameterDefinition parameter = source.Parameters[i];
                copy.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes, parameter.ParameterType));
            }

            MethodBody from = source.Body;
            MethodBody to = copy.Body;
            to.InitLocals = from.InitLocals;
            Dictionary<VariableDefinition, VariableDefinition> variables = new Dictionary<VariableDefinition, VariableDefinition>();
            for (int i = 0; i < from.Variables.Count; i++)
            {
                VariableDefinition variable = new VariableDefinition(from.Variables[i].VariableType);
                variables.Add(from.Variables[i], variable);
                to.Variables.Add(variable);
            }

            Dictionary<Instruction, Instruction> map = new Dictionary<Instruction, Instruction>();
            for (int i = 0; i < from.Instructions.Count; i++)
            {
                Instruction original = from.Instructions[i];
                Instruction clone = Instruction.Create(OpCodes.Nop);
                clone.OpCode = original.OpCode;
                clone.Operand = original.Operand;
                map.Add(original, clone);
                to.Instructions.Add(clone);
            }

            for (int i = 0; i < to.Instructions.Count; i++)
            {
                Instruction clone = to.Instructions[i];
                object operand = clone.Operand;
                if (operand is Instruction target)
                {
                    clone.Operand = map[target];
                }
                else if (operand is Instruction[] targets)
                {
                    Instruction[] mapped = new Instruction[targets.Length];
                    for (int k = 0; k < targets.Length; k++)
                    {
                        mapped[k] = map[targets[k]];
                    }

                    clone.Operand = mapped;
                }
                else if (operand is VariableDefinition variable)
                {
                    clone.Operand = variables[variable];
                }
                else if (operand is ParameterDefinition parameter)
                {
                    clone.Operand = parameter == from.ThisParameter ? to.ThisParameter : copy.Parameters[parameter.Index];
                }
            }

            for (int i = 0; i < from.ExceptionHandlers.Count; i++)
            {
                ExceptionHandler handler = from.ExceptionHandlers[i];
                to.ExceptionHandlers.Add(new ExceptionHandler(handler.HandlerType)
                {
                    CatchType = handler.CatchType,
                    TryStart = MapOrNull(map, handler.TryStart),
                    TryEnd = MapOrNull(map, handler.TryEnd),
                    HandlerStart = MapOrNull(map, handler.HandlerStart),
                    HandlerEnd = MapOrNull(map, handler.HandlerEnd),
                    FilterStart = MapOrNull(map, handler.FilterStart)
                });
            }

            return copy;
        }

        private static Instruction MapOrNull(Dictionary<Instruction, Instruction> map, Instruction instruction)
        {
            return instruction != null ? map[instruction] : null;
        }

        private static string UniqueName(TypeDefinition type, string name)
        {
            string candidate = name;
            int suffix = 1;
            while (HasMethodNamed(type, candidate))
            {
                candidate = name + suffix++;
            }

            return candidate;
        }

        private static bool HasMethodNamed(TypeDefinition type, string name)
        {
            for (int i = 0; i < type.Methods.Count; i++)
            {
                if (type.Methods[i].Name == name)
                {
                    return true;
                }
            }

            return false;
        }

        private MethodReference CreatePreserveAttribute()
        {
            TypeDefinition existing = _module.GetType(GeneratedNamespace, PreserveName);
            TypeDefinition attribute = existing;
            if (attribute == null)
            {
                TypeReference baseType = new TypeReference("System", "Attribute", _module, _corlib, false);
                attribute = new TypeDefinition(GeneratedNamespace, PreserveName,
                    TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class, baseType);
                MethodDefinition ctor = new MethodDefinition(".ctor",
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, _module.TypeSystem.Void);
                ILProcessor il = ctor.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, new MethodReference(".ctor", _module.TypeSystem.Void, baseType) { HasThis = true });
                il.Emit(OpCodes.Ret);
                attribute.Methods.Add(ctor);
                _module.Types.Add(attribute);
                _stats.AddedTypes++;
            }

            for (int i = 0; i < attribute.Methods.Count; i++)
            {
                if (attribute.Methods[i].IsConstructor && !attribute.Methods[i].IsStatic)
                {
                    return attribute.Methods[i];
                }
            }

            throw new InvalidOperationException("PreserveAttribute 생성자를 찾지 못했습니다.");
        }

        private void AddPreserve(ICustomAttributeProvider target)
        {
            target.CustomAttributes.Add(new CustomAttribute(_preserveCtor));
            _stats.PreservedMembers++;
        }

        private void AddInternalsVisibleTo(AssemblyDefinition assembly)
        {
            const string attributeName = "System.Runtime.CompilerServices.InternalsVisibleToAttribute";
            for (int i = 0; i < assembly.CustomAttributes.Count; i++)
            {
                CustomAttribute existing = assembly.CustomAttributes[i];
                if (existing.AttributeType.FullName == attributeName && existing.ConstructorArguments.Count == 1
                    && existing.ConstructorArguments[0].Value as string == HotfixNames.PatchAssemblyName)
                {
                    return;
                }
            }

            TypeReference type = new TypeReference("System.Runtime.CompilerServices", "InternalsVisibleToAttribute", _module, _corlib, false);
            MethodReference ctor = new MethodReference(".ctor", _module.TypeSystem.Void, type) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(_module.TypeSystem.String));
            CustomAttribute attribute = new CustomAttribute(ctor);
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(_module.TypeSystem.String, HotfixNames.PatchAssemblyName));
            assembly.CustomAttributes.Add(attribute);
        }

        #endregion
    }
}
