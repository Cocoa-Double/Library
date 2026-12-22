using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 메서드 본문 IL 과 시그니처의 해시입니다. MVID 처럼 컴파일마다 바뀔 수 있는 값이나 메타데이터 토큰·바이트 오프셋에 기대지 않고, 같은 소스면 같은 값이 나오게 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 명령어마다 opcode 와 피연산자를 정규화한 문자열로 바꿔 SHA-256 을 냅니다. 피연산자는 멤버·타입 전체 이름, 분기 대상은 명령어 번호, 지역 변수·인자는 슬롯 번호입니다.
    /// 같은 뜻의 다른 표기 — 짧은/긴 분기, ldarg.1 과 ldarg 1, ldloc.0 과 ldloc 0, ldc.i4.5·ldc.i4.s 5·ldc.i4 5 — 는 하나로 맞춥니다. 주입기가 본문 형식을 줄여(Optimize) 써도 해시가 같게 하려는 것입니다.
    /// 실수 상수는 문자열 표기가 아니라 비트 값(16 진수)으로 적어(-0.0 과 0.0, NaN 종류, 문화권 표기 차이) 다른 값이 같은 해시가 되지 않게 하고,
    /// 문자열 상수는 길이를 앞에 붙여(길이:내용) 줄바꿈·따옴표가 든 문자열이 다른 명령어 줄처럼 읽혀 같은 해시가 되는 모호성을 없앱니다.
    /// 예외 처리 블록과 지역 변수 타입도 넣습니다.
    /// </para>
    /// <para>
    /// 주입된 메서드는 앞에 붙은 분기를 떼고 원래 본문만 해시할 수 있습니다(<see cref="ComputeOriginal"/>). Suggest Patch Targets 가 주입된 DLL 과 주입 전 DLL 을 같은 기준으로 비교하기 위해서입니다.
    /// 어셈블리 전체를 해시할 때는 <see cref="Hasher"/> 하나를 만들어 SHA256 객체, 문자열 버퍼, 멤버 이름 캐시를 재사용합니다(멤버 FullName 은 만들 때마다 문자열을 새로 만듦).
    /// </para>
    /// </remarks>
    public static class HotfixIlHash
    {
        #region Nested Types

        /// <summary>해시 계산 상태를 재사용하는 계산기입니다. 스레드에 안전하지 않습니다.</summary>
        public sealed class Hasher : IDisposable
        {
            private readonly SHA256 _sha = SHA256.Create() ?? new SHA256Managed();
            private readonly StringBuilder _builder = new StringBuilder(4096);
            private readonly Dictionary<MemberReference, string> _names = new Dictionary<MemberReference, string>();
            private readonly Dictionary<Instruction, int> _indices = new Dictionary<Instruction, int>();

            /// <summary>메서드 본문 전체의 해시. 본문이 없으면 빈 문자열.</summary>
            public string Compute(MethodDefinition method)
            {
                return method.HasBody ? HashBuilder(Describe(method, 0)) : string.Empty;
            }

            /// <summary>주입 분기를 뗀 원래 본문의 해시.</summary>
            public string ComputeOriginal(MethodDefinition method)
            {
                return method.HasBody ? HashBuilder(Describe(method, CountPrologue(method.Body))) : string.Empty;
            }

            /// <summary>문자열의 SHA-256(소문자 16 진수).</summary>
            public string Hash(string text)
            {
                return ToHex(_sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }

            /// <summary>캐시한 멤버 전체 이름.</summary>
            public string NameOf(MemberReference member)
            {
                if (!_names.TryGetValue(member, out string name))
                {
                    name = member.FullName;
                    _names.Add(member, name);
                }

                return name;
            }

            public void Dispose()
            {
                _sha.Dispose();
            }

            private string HashBuilder(StringBuilder builder)
            {
                return Hash(builder.ToString());
            }

            private StringBuilder Describe(MethodDefinition method, int skip)
            {
                MethodBody body = method.Body;
                IList<Instruction> instructions = body.Instructions;
                _indices.Clear();
                for (int i = 0; i < instructions.Count; i++)
                {
                    _indices[instructions[i]] = i - skip;
                }

                StringBuilder builder = _builder;
                builder.Length = 0;
                builder.Append("locals:");
                for (int i = 0; i < body.Variables.Count; i++)
                {
                    builder.Append(NameOf(body.Variables[i].VariableType)).Append(';');
                }

                builder.Append('\n');
                for (int i = skip; i < instructions.Count; i++)
                {
                    AppendInstruction(builder, method, instructions[i]);
                    builder.Append('\n');
                }

                for (int i = 0; i < body.ExceptionHandlers.Count; i++)
                {
                    ExceptionHandler handler = body.ExceptionHandlers[i];
                    builder.Append("eh ").Append(handler.HandlerType).Append(' ')
                        .Append(Index(handler.TryStart)).Append(' ').Append(Index(handler.TryEnd)).Append(' ')
                        .Append(Index(handler.HandlerStart)).Append(' ').Append(Index(handler.HandlerEnd)).Append(' ')
                        .Append(Index(handler.FilterStart)).Append(' ')
                        .Append(handler.CatchType != null ? NameOf(handler.CatchType) : "-").Append('\n');
                }

                return builder;
            }

            //== 같은 뜻의 다른 표기를 하나로 맞춰 씁니다.
            private void AppendInstruction(StringBuilder builder, MethodDefinition method, Instruction instruction)
            {
                Code code = instruction.OpCode.Code;
                switch (code)
                {
                    case Code.Ldarg_0: case Code.Ldarg_1: case Code.Ldarg_2: case Code.Ldarg_3:
                        builder.Append("ldarg a").Append(code - Code.Ldarg_0);
                        return;
                    case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3:
                        builder.Append("ldloc v").Append(code - Code.Ldloc_0);
                        return;
                    case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3:
                        builder.Append("stloc v").Append(code - Code.Stloc_0);
                        return;
                    case Code.Ldc_I4_M1: case Code.Ldc_I4_0: case Code.Ldc_I4_1: case Code.Ldc_I4_2: case Code.Ldc_I4_3:
                    case Code.Ldc_I4_4: case Code.Ldc_I4_5: case Code.Ldc_I4_6: case Code.Ldc_I4_7: case Code.Ldc_I4_8:
                        builder.Append("ldc.i4 ").Append((code - Code.Ldc_I4_0).ToString(CultureInfo.InvariantCulture));
                        return;
                    case Code.Ldc_I4_S:
                        builder.Append("ldc.i4 ").Append(((sbyte)instruction.Operand).ToString(CultureInfo.InvariantCulture));
                        return;
                }

                string name = instruction.OpCode.Name;
                if (name.EndsWith(".s", StringComparison.Ordinal))
                {
                    name = name.Substring(0, name.Length - 2);
                }

                builder.Append(name).Append(' ');
                object operand = instruction.Operand;
                if (operand == null)
                {
                    return;
                }

                if (operand is Instruction target)
                {
                    builder.Append('@').Append(Index(target));
                }
                else if (operand is Instruction[] targets)
                {
                    for (int i = 0; i < targets.Length; i++)
                    {
                        builder.Append('@').Append(Index(targets[i])).Append(',');
                    }
                }
                else if (operand is VariableDefinition variable)
                {
                    builder.Append('v').Append(variable.Index);
                }
                else if (operand is ParameterDefinition parameter)
                {
                    builder.Append('a').Append(HotfixIl.ArgumentIndex(method, parameter));
                }
                else if (operand is MemberReference member)
                {
                    builder.Append(NameOf(member));
                }
                else if (operand is string text)
                {
                    //== 길이 접두사로 경계를 정합니다. 내용에 줄바꿈이 있어도 다음 명령어 줄과 섞이지 않습니다.
                    builder.Append('s').Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
                }
                else if (operand is float single)
                {
                    builder.Append("r4:").Append(BitConverter.ToInt32(BitConverter.GetBytes(single), 0).ToString("x8", CultureInfo.InvariantCulture));
                }
                else if (operand is double real)
                {
                    builder.Append("r8:").Append(BitConverter.DoubleToInt64Bits(real).ToString("x16", CultureInfo.InvariantCulture));
                }
                else if (operand is IFormattable number)
                {
                    builder.Append(number.ToString(null, CultureInfo.InvariantCulture));
                }
                else
                {
                    builder.Append(operand);
                }
            }

            private int Index(Instruction instruction)
            {
                return instruction != null && _indices.TryGetValue(instruction, out int index) ? index : -1;
            }
        }

        #endregion

        #region Public API

        /// <summary>메서드 본문 전체의 해시(소문자 16 진수 64 자). 본문이 없으면 빈 문자열.</summary>
        public static string Compute(MethodDefinition method)
        {
            using (Hasher hasher = new Hasher())
            {
                return hasher.Compute(method);
            }
        }

        /// <summary>주입 분기를 뗀 원래 본문의 해시. 주입되지 않은 메서드면 Compute 와 같습니다.</summary>
        public static string ComputeOriginal(MethodDefinition method)
        {
            using (Hasher hasher = new Hasher())
            {
                return hasher.ComputeOriginal(method);
            }
        }

        /// <summary>시그니처 문자열(정적/인스턴스 + Cecil 전체 이름).</summary>
        public static string Signature(MethodReference method)
        {
            return (method.HasThis ? "instance " : "static ") + method.FullName;
        }

        /// <summary>시그니처 해시(16 진수 16 자).</summary>
        public static string SignatureHash(MethodReference method)
        {
            return Hash(Signature(method)).Substring(0, 16);
        }

        /// <summary>문자열의 SHA-256(소문자 16 진수).</summary>
        public static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create() ?? new SHA256Managed())
            {
                return ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }
        }

        /// <summary>
        /// 본문 앞의 주입 분기 길이(명령어 수). 패턴은 ldsfld __HotfixSlots::S → dup → brfalse POP → ldarg… → callvirt Invoke → ret → POP: pop 입니다. 없으면 0.
        /// </summary>
        public static int CountPrologue(MethodBody body)
        {
            IList<Instruction> instructions = body.Instructions;
            if (instructions.Count < 5 || instructions[0].OpCode.Code != Code.Ldsfld || !IsSlotField(instructions[0].Operand as FieldReference)
                || instructions[1].OpCode.Code != Code.Dup)
            {
                return 0;
            }

            Code branch = instructions[2].OpCode.Code;
            if (branch != Code.Brfalse && branch != Code.Brfalse_S)
            {
                return 0;
            }

            Instruction pop = instructions[2].Operand as Instruction;
            int index = pop != null ? instructions.IndexOf(pop) : -1;
            return index > 2 && pop.OpCode.Code == Code.Pop ? index + 1 : 0;
        }

        #endregion

        #region Private Helpers

        private static bool IsSlotField(FieldReference field)
        {
            return field != null && field.DeclaringType != null && field.DeclaringType.Name == HotfixNames.SlotsType;
        }

        private static string ToHex(byte[] bytes)
        {
            StringBuilder builder = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        #endregion
    }
}
