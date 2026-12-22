using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 메서드 본문을 고치기 전후의 IL 형식 맞추기입니다(Mono.Cecil.Rocks 의 SimplifyMacros/OptimizeMacros 와 같은 일을 이 라이브러리 안에서 함).
    /// </summary>
    /// <remarks>
    /// <para>
    /// 짧은 분기(br.s, brtrue.s …)는 -128~127 바이트 안만 가리킬 수 있습니다. 본문 가운데에 명령어를 끼워 넣으면(패치 재작성의 통로 호출, ldobj, 임시 변수) 거리가 늘어 범위를 넘을 수 있고,
    /// 그대로 쓰면 Cecil 이 잘린 오프셋을 써 잘못된 곳으로 뛰는 IL 이 됩니다. 그래서 고치기 전에 <see cref="ExpandBranches"/> 로 모든 짧은 분기를 긴 분기로 바꾸고,
    /// 고친 뒤 <see cref="Optimize"/> 로 범위 안의 분기를 다시 짧게 줄입니다. 줄이면 거리는 줄어들기만 하므로, 한 번 들어맞은 분기는 계속 들어맞습니다(줄일 것이 없을 때까지 반복).
    /// </para>
    /// <para>
    /// Optimize 는 인자·지역 변수·정수 상수도 짧은 형식(ldarg.0~3, ldarg.s, ldloc.0~3, ldc.i4.0~8, ldc.i4.s)으로 바꿉니다. 주입 분기의 크기를 줄이기 위해서입니다.
    /// </para>
    /// </remarks>
    public static class HotfixIl
    {
        #region Static Fields

        private static readonly Dictionary<Code, OpCode> ShortToLong = new Dictionary<Code, OpCode>
        {
            { Code.Br_S, OpCodes.Br }, { Code.Brfalse_S, OpCodes.Brfalse }, { Code.Brtrue_S, OpCodes.Brtrue }, { Code.Beq_S, OpCodes.Beq },
            { Code.Bge_S, OpCodes.Bge }, { Code.Bgt_S, OpCodes.Bgt }, { Code.Ble_S, OpCodes.Ble }, { Code.Blt_S, OpCodes.Blt },
            { Code.Bne_Un_S, OpCodes.Bne_Un }, { Code.Bge_Un_S, OpCodes.Bge_Un }, { Code.Bgt_Un_S, OpCodes.Bgt_Un }, { Code.Ble_Un_S, OpCodes.Ble_Un },
            { Code.Blt_Un_S, OpCodes.Blt_Un }, { Code.Leave_S, OpCodes.Leave }
        };

        private static readonly Dictionary<Code, OpCode> LongToShort = new Dictionary<Code, OpCode>
        {
            { Code.Br, OpCodes.Br_S }, { Code.Brfalse, OpCodes.Brfalse_S }, { Code.Brtrue, OpCodes.Brtrue_S }, { Code.Beq, OpCodes.Beq_S },
            { Code.Bge, OpCodes.Bge_S }, { Code.Bgt, OpCodes.Bgt_S }, { Code.Ble, OpCodes.Ble_S }, { Code.Blt, OpCodes.Blt_S },
            { Code.Bne_Un, OpCodes.Bne_Un_S }, { Code.Bge_Un, OpCodes.Bge_Un_S }, { Code.Bgt_Un, OpCodes.Bgt_Un_S }, { Code.Ble_Un, OpCodes.Ble_Un_S },
            { Code.Blt_Un, OpCodes.Blt_Un_S }, { Code.Leave, OpCodes.Leave_S }
        };

        private static readonly OpCode[] LdargMacros = { OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Ldarg_2, OpCodes.Ldarg_3 };
        private static readonly OpCode[] LdlocMacros = { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
        private static readonly OpCode[] StlocMacros = { OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3 };
        private static readonly OpCode[] LdcMacros = { OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2, OpCodes.Ldc_I4_3, OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6, OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8 };

        #endregion

        #region Public API

        /// <summary>모든 짧은 분기를 긴 분기로 바꿉니다. 본문 가운데에 명령어를 끼우기 전에 부릅니다.</summary>
        public static void ExpandBranches(MethodBody body)
        {
            for (int i = 0; i < body.Instructions.Count; i++)
            {
                Instruction instruction = body.Instructions[i];
                if (ShortToLong.TryGetValue(instruction.OpCode.Code, out OpCode longForm))
                {
                    instruction.OpCode = longForm;
                }
            }
        }

        /// <summary>범위 안의 분기와 인자·지역 변수·상수를 짧은 형식으로 바꿉니다. 본문을 고친 뒤 부릅니다.</summary>
        public static void Optimize(MethodBody body)
        {
            MethodDefinition method = body.Method;
            for (int i = 0; i < body.Instructions.Count; i++)
            {
                Instruction instruction = body.Instructions[i];
                switch (instruction.OpCode.Code)
                {
                    case Code.Ldarg:
                    case Code.Ldarg_S:
                    {
                        int index = ArgumentIndex(method, instruction.Operand as ParameterDefinition);
                        if (index >= 0 && index < 4)
                        {
                            instruction.OpCode = LdargMacros[index];
                            instruction.Operand = null;
                        }
                        else if (index >= 0 && index < 256)
                        {
                            instruction.OpCode = OpCodes.Ldarg_S;
                        }

                        break;
                    }

                    case Code.Ldarga:
                    case Code.Starg:
                    {
                        int index = ArgumentIndex(method, instruction.Operand as ParameterDefinition);
                        if (index >= 0 && index < 256)
                        {
                            instruction.OpCode = instruction.OpCode.Code == Code.Ldarga ? OpCodes.Ldarga_S : OpCodes.Starg_S;
                        }

                        break;
                    }
                    case Code.Ldloc:
                    case Code.Ldloc_S:
                        ShortenLocal(instruction, LdlocMacros, OpCodes.Ldloc_S);
                        break;
                    case Code.Stloc:
                    case Code.Stloc_S:
                        ShortenLocal(instruction, StlocMacros, OpCodes.Stloc_S);
                        break;
                    case Code.Ldloca:
                        if (instruction.Operand is VariableDefinition variable && variable.Index < 256)
                        {
                            instruction.OpCode = OpCodes.Ldloca_S;
                        }

                        break;
                    case Code.Ldc_I4:
                    {
                        int value = (int)instruction.Operand;
                        if (value >= 0 && value <= 8)
                        {
                            instruction.OpCode = LdcMacros[value];
                            instruction.Operand = null;
                        }
                        else if (value == -1)
                        {
                            instruction.OpCode = OpCodes.Ldc_I4_M1;
                            instruction.Operand = null;
                        }
                        else if (value >= sbyte.MinValue && value <= sbyte.MaxValue)
                        {
                            instruction.OpCode = OpCodes.Ldc_I4_S;
                            instruction.Operand = (sbyte)value;
                        }

                        break;
                    }
                }
            }

            ExpandBranches(body);
            bool changed = true;
            while (changed)
            {
                changed = false;
                ComputeOffsets(body);
                for (int i = 0; i < body.Instructions.Count; i++)
                {
                    Instruction instruction = body.Instructions[i];
                    if (!LongToShort.TryGetValue(instruction.OpCode.Code, out OpCode shortForm) || !(instruction.Operand is Instruction target))
                    {
                        continue;
                    }

                    //== 짧은 분기는 2 바이트, 거리는 다음 명령어의 오프셋 기준입니다.
                    int distance = target.Offset - (instruction.Offset + 2);
                    if (distance >= sbyte.MinValue && distance <= sbyte.MaxValue)
                    {
                        instruction.OpCode = shortForm;
                        changed = true;
                    }
                }
            }

            ComputeOffsets(body);
        }

        /// <summary>본문 IL 바이트 수(명령어 크기 합).</summary>
        public static int CodeSize(MethodBody body)
        {
            int size = 0;
            for (int i = 0; i < body.Instructions.Count; i++)
            {
                size += body.Instructions[i].GetSize();
            }

            return size;
        }

        /// <summary>인자 슬롯 번호(인스턴스 메서드는 this 가 0). 모르면 -1.</summary>
        public static int ArgumentIndex(MethodDefinition method, ParameterDefinition parameter)
        {
            if (parameter == null)
            {
                return -1;
            }

            //== 정적 메서드나 아직 타입에 붙이지 않은 메서드는 ThisParameter 를 물으면 Cecil 이 예외를 냅니다.
            if (method.HasThis && method.DeclaringType != null && method.HasBody && parameter == method.Body.ThisParameter)
            {
                return 0;
            }

            return parameter.Index + (method.HasThis ? 1 : 0);
        }

        #endregion

        #region Private Helpers

        private static void ShortenLocal(Instruction instruction, OpCode[] macros, OpCode shortForm)
        {
            if (!(instruction.Operand is VariableDefinition variable))
            {
                return;
            }

            if (variable.Index < 4)
            {
                instruction.OpCode = macros[variable.Index];
                instruction.Operand = null;
            }
            else if (variable.Index < 256)
            {
                instruction.OpCode = shortForm;
            }
        }

        private static void ComputeOffsets(MethodBody body)
        {
            int offset = 0;
            for (int i = 0; i < body.Instructions.Count; i++)
            {
                body.Instructions[i].Offset = offset;
                offset += body.Instructions[i].GetSize();
            }
        }

        #endregion
    }
}
