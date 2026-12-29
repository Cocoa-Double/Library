using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 컴파일된 패치 DLL 을 기준 빌드에 맞게 다시 씁니다(패치 빌더의 두 번째 단계). UnityEditor 를 쓰지 않아 테스트가 직접 부릅니다.
    /// </summary>
    /// <remarks>
    /// <para><b>하는 일</b></para>
    /// <list type="number">
    /// <item>어셈블리 이름을 CocoaHotfixPatch 로 바꿉니다. 대상 어셈블리가 이 이름에 InternalsVisibleTo 를 주므로 internal 멤버는 그대로 씁니다.</item>
    /// <item>[HotfixPatch] 정적 메서드마다 기준 빌드의 hotfix-map 에서 슬롯을 찾고, 시그니처가 원본과 똑같은지(인스턴스면 첫 인자 self, 구조체는 ref self) 봅니다. 시그니처 변경은 거부합니다.</item>
    /// <item>금지 호출(리플렉션, 네이티브 호출, 네트워크, 프로세스, 결제·광고·인증·보안 API, 패치·핫픽스 기반 코드)과 calli, P/Invoke 를 찾으면 실패합니다. 패치는 버그 수정용이지 기능 배포 통로가 아니기 때문입니다.</item>
    /// <item>패치 안에서 정의한 타입(보조 구조체·클래스)과 그 필드, 패치 타입의 정적 필드는 허용합니다. 필드 타입에도 금지 규칙은 그대로 적용합니다.
    /// 패치의 정적 상태는 패치 어셈블리에 속하므로 앱을 다시 켜거나 패치가 바뀌면 처음 값으로 돌아가고, 원본 타입에 새 필드를 더하는 것은 아닙니다.</item>
    /// <item>기준 빌드에서 private·protected 인 멤버 접근을 그 타입의 T/__HotfixAccess 통로 호출로 바꿉니다:
    /// ldfld → call ref 통로 + ldobj, stfld → 임시 지역 변수 + call ref 통로 + stobj, ldflda → call ref 통로, 메서드 호출 → call 통로(self 가 첫 인자라 스택 모양이 같음), newobj → call New_ 통로.
    /// 통로가 없는 멤버(주입 대상이 없는 타입의 private 멤버), 기준 빌드에 없는 멤버(새 멤버 추가), private 메서드를 가리키는 ldftn 은 실패입니다.</item>
    /// <item>패치 메서드와 그 타입을 public 으로 열고, 진입 타입 CocoaHotfixPatchEntry.Apply() 를 만듭니다. Apply 는 대상 어셈블리마다 GetBuildId() 가 기준 빌드 값과 같은지 먼저 모두 보고
    /// (하나라도 다르면 아무것도 대입하지 않고 -1), 같으면 ldftn + newobj 로 델리게이트를 만들어 슬롯 필드에 직접 대입합니다. 리플렉션이 없습니다.</item>
    /// </list>
    /// </remarks>
    public static partial class HotfixPatchRewriter
    {
        #region Constants

        private const string PatchAttribute = "Cocoa.Lib.Hotfix.HotfixPatchAttribute";

        #endregion

        #region Static Fields

        private static readonly object RuntimeLock = new object();
        private static MetadataResolver _runtimeMetadata;

        #endregion

        #region Nested Types

        private sealed class PatchBinding
        {
            public MethodDefinition Patch;
            public AssemblyDefinition BaseAssembly;
            public FieldDefinition Slot;
            public string Description;
        }

        #endregion

        #region Public API

        /// <summary>패치 어셈블리를 제자리에서 다시 씁니다.</summary>
        /// <param name="patch">컴파일된 패치(메모리).</param>
        /// <param name="baseAssemblies">기준 빌드의 주입된 어셈블리(publicize 하지 않은 원본).</param>
        /// <param name="map">기준 빌드의 hotfix-map.</param>
        public static HotfixPatchRewriteResult Rewrite(AssemblyDefinition patch, IList<AssemblyDefinition> baseAssemblies, HotfixMap map, HotfixPatchRewriteOptions options)
        {
            options = options ?? new HotfixPatchRewriteOptions();
            HotfixPatchRewriteResult result = new HotfixPatchRewriteResult();
            ModuleDefinition module = patch.MainModule;
            Dictionary<string, AssemblyDefinition> bases = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);
            for (int i = 0; i < baseAssemblies.Count; i++)
            {
                bases[baseAssemblies[i].Name.Name] = baseAssemblies[i];
            }

            patch.Name.Name = HotfixNames.PatchAssemblyName;
            module.Name = HotfixNames.PatchAssemblyName + ".dll";
            if (module.GetType(HotfixNames.PatchEntryType) != null)
            {
                result.Errors.Add("이미 재작성된 패치입니다.");
                return result;
            }

            List<PatchBinding> bindings = CollectPatches(module, bases, map, result);
            if (options.MaxPatchMethods > 0 && bindings.Count > options.MaxPatchMethods)
            {
                result.Errors.Add($"패치 메서드가 {bindings.Count} 개로 상한 {options.MaxPatchMethods} 개를 넘습니다(설정 MaxPatchMethods).");
            }

            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(module))
            {
                if (type.Name == "<Module>")
                {
                    //== <Module> 의 정적 생성자는 어셈블리를 올리는 순간(모듈 초기화) 돌아 Apply 전 검사를 건너뜁니다. 메서드·필드를 두지 못하게 합니다.
                    if (type.Methods.Count > 0 || type.Fields.Count > 0)
                    {
                        result.Errors.Add("<Module> 에 메서드나 필드(모듈 초기화 .cctor 등)를 둘 수 없습니다.");
                    }

                    continue;
                }

                CheckDefinitionTypes(type, options, result.Errors);
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    if (method.IsPInvokeImpl || method.IsInternalCall)
                    {
                        result.Errors.Add($"네이티브 호출(P/Invoke)은 패치에 쓸 수 없습니다: {method.FullName}");
                        continue;
                    }

                    if (method.HasBody)
                    {
                        string unsafeCode = CheckUnsafe(method);
                        if (unsafeCode != null)
                        {
                            result.Errors.Add(unsafeCode);
                            continue;
                        }

                        RewriteBody(method, bases, map, options, result);
                    }
                }
            }

            if (!result.Success)
            {
                return result;
            }

            if (bindings.Count == 0)
            {
                result.Errors.Add("[HotfixPatch] 가 붙은 메서드가 없습니다.");
                return result;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                OpenUp(bindings[i].Patch);
                result.Patched.Add(bindings[i].Description);
            }

            GenerateEntry(module, bindings);
            return result;
        }

        /// <summary>
        /// 재작성이 끝난 패치 DLL 을 다시 검사합니다(서명 도구가 code 항목을 서명하기 직전에 부름). 문제 목록을 돌려주며 비어 있으면 통과입니다.
        /// </summary>
        /// <remarks>
        /// 진입 타입 CocoaHotfixPatchEntry.Apply() 가 있어야 하고, 진입 타입 밖의 모든 명령어가 금지 규칙(<see cref="CheckInstruction"/>)을 통과해야 합니다.
        /// 진입 타입 안은 재작성기가 만드는 모양 — GetBuildId 비교, ldftn 패치 메서드, 슬롯 델리게이트 생성과 대입 — 만 허용합니다. 재작성기를 거치지 않고 손으로 만든 DLL 을 막기 위해서입니다.
        /// </remarks>
        public static List<string> Inspect(AssemblyDefinition patch, HotfixPatchRewriteOptions options)
        {
            return Inspect(patch, options, null);
        }

        /// <summary>기준 빌드의 어셈블리(baseAssemblies)를 알려 주면 그 어셈블리를 가리키는 호출을 이름으로 직접 찾습니다. 그 밖은 패치를 읽은 해석기로 찾고, 찾지 못하면 거부합니다.</summary>
        public static List<string> Inspect(AssemblyDefinition patch, HotfixPatchRewriteOptions options, IList<AssemblyDefinition> baseAssemblies)
        {
            options = options ?? new HotfixPatchRewriteOptions();
            Dictionary<string, AssemblyDefinition> bases = ToDictionary(baseAssemblies);
            List<string> problems = new List<string>();
            ModuleDefinition module = patch.MainModule;
            if (patch.Name.Name != HotfixNames.PatchAssemblyName)
            {
                problems.Add($"어셈블리 이름이 {HotfixNames.PatchAssemblyName} 가 아닙니다: {patch.Name.Name}");
            }

            TypeDefinition entry = module.GetType(HotfixNames.PatchEntryType);
            MethodDefinition apply = null;
            for (int i = 0; entry != null && i < entry.Methods.Count; i++)
            {
                if (entry.Methods[i].Name == HotfixNames.PatchEntryMethod && entry.Methods[i].IsStatic && entry.Methods[i].Parameters.Count == 0)
                {
                    apply = entry.Methods[i];
                }
            }

            if (apply == null)
            {
                problems.Add($"진입 메서드 {HotfixNames.PatchEntryType}.{HotfixNames.PatchEntryMethod}() 가 없습니다. 패치 빌더로 만든 DLL 만 서명할 수 있습니다.");
            }

            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(module))
            {
                if (type.Name == "<Module>")
                {
                    if (type.Methods.Count > 0 || type.Fields.Count > 0)
                    {
                        problems.Add("<Module> 에 메서드나 필드(모듈 초기화 .cctor 등)가 있습니다.");
                    }

                    continue;
                }

                HotfixPatchRewriteResult fields = new HotfixPatchRewriteResult();
                if (type != entry)
                {
                    CheckDefinitionTypes(type, options, fields.Errors);
                    problems.AddRange(fields.Errors);
                }

                for (int m = 0; m < type.Methods.Count; m++)
                {
                    MethodDefinition method = type.Methods[m];
                    if (method.IsPInvokeImpl || method.IsInternalCall)
                    {
                        problems.Add($"네이티브 호출(P/Invoke) 메서드가 있습니다: {method.FullName}");
                        continue;
                    }

                    if (!method.HasBody)
                    {
                        continue;
                    }

                    if (method == apply)
                    {
                        string shape = CheckEntryShape(apply);
                        if (shape != null)
                        {
                            problems.Add(shape + " — " + method.FullName);
                        }
                    }

                    string unsafeCode = CheckUnsafe(method);
                    if (unsafeCode != null)
                    {
                        problems.Add(unsafeCode);
                        continue;
                    }

                    for (int i = 0; i < method.Body.Instructions.Count; i++)
                    {
                        Instruction instruction = method.Body.Instructions[i];
                        string problem = type == entry ? CheckEntryInstruction(instruction, module, bases) : CheckInstruction(instruction, module, options, bases);
                        if (problem == null && type == entry && instruction.OpCode.Code == Code.Ldftn)
                        {
                            problem = CheckEntryBinding(instruction, bases);
                        }

                        if (problem == null && options.HybridClr && type != entry)
                        {
                            problem = CheckHybridClrCall(instruction, bases);
                        }

                        if (problem != null)
                        {
                            problems.Add(problem + " — " + method.FullName);
                        }
                    }
                }
            }

            return problems;
        }

        #endregion

        #region Private Helpers - Patches

        private static List<PatchBinding> CollectPatches(ModuleDefinition module, Dictionary<string, AssemblyDefinition> bases, HotfixMap map, HotfixPatchRewriteResult result)
        {
            List<PatchBinding> bindings = new List<PatchBinding>();
            HashSet<string> usedSlots = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(module))
            {
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    CustomAttribute attribute = HotfixCecil.FindAttribute(method, PatchAttribute);
                    if (attribute == null)
                    {
                        continue;
                    }

                    if (!method.IsStatic || method.HasGenericParameters || type.HasGenericParameters)
                    {
                        result.Errors.Add($"[HotfixPatch] 는 제네릭이 아닌 정적 메서드에만 붙입니다: {method.FullName}");
                        continue;
                    }

                    TypeReference targetType = attribute.ConstructorArguments[0].Value as TypeReference;
                    string targetName = attribute.ConstructorArguments[1].Value as string;
                    if (targetType == null || string.IsNullOrEmpty(targetName))
                    {
                        result.Errors.Add($"[HotfixPatch] 의 대상이 비었습니다: {method.FullName}");
                        continue;
                    }

                    string assemblyName = ScopeName(targetType);
                    if (assemblyName == null || !bases.TryGetValue(assemblyName, out AssemblyDefinition baseAssembly))
                    {
                        result.Errors.Add($"{method.Name}: 대상 타입 {targetType.FullName} 의 어셈블리 '{assemblyName}' 는 기준 빌드에서 주입되지 않았습니다.");
                        continue;
                    }

                    HotfixMapAssembly mapAssembly = map?.FindAssembly(assemblyName);
                    TypeDefinition targetDefinition = baseAssembly.MainModule.GetType(targetType.FullName);
                    if (mapAssembly == null || targetDefinition == null)
                    {
                        result.Errors.Add($"{method.Name}: 기준 빌드에 {targetType.FullName} 가 없습니다.");
                        continue;
                    }

                    List<MethodDefinition> overloads = FindOverloads(targetDefinition, targetName, ReadParameterTypes(attribute));
                    if (overloads.Count != 1)
                    {
                        result.Errors.Add(overloads.Count == 0
                            ? $"{method.Name}: {targetType.FullName}.{targetName} 를 찾지 못했습니다(ParameterTypes 확인)."
                            : $"{method.Name}: {targetType.FullName}.{targetName} 오버로드가 {overloads.Count} 개입니다. [HotfixPatch(..., ParameterTypes = new[] {{ ... }})] 로 고르세요.");
                        continue;
                    }

                    MethodDefinition target = overloads[0];
                    HotfixMapSlot slot = FindSlot(mapAssembly, target.FullName);
                    if (slot == null)
                    {
                        result.Errors.Add($"{method.Name}: {target.FullName} 는 기준 빌드에서 주입되지 않았습니다([Hotfixable] 누락, [NoHotfix], 금지 대상 또는 자동 제외).");
                        continue;
                    }

                    if (!usedSlots.Add(assemblyName + "/" + slot.field))
                    {
                        result.Errors.Add($"{method.Name}: {target.FullName} 를 바꾸는 패치가 둘 이상입니다.");
                        continue;
                    }

                    string mismatch = CompareSignature(method, target);
                    if (mismatch != null)
                    {
                        result.Errors.Add($"{method.Name}: 시그니처가 원본과 다릅니다(시그니처 변경 불가) — {mismatch}");
                        continue;
                    }

                    TypeDefinition slots = baseAssembly.MainModule.GetType(HotfixNames.SlotsType);
                    FieldDefinition slotField = slots?.Fields.Count > 0 ? FindField(slots, slot.field) : null;
                    if (slotField == null)
                    {
                        result.Errors.Add($"{method.Name}: 기준 빌드의 슬롯 {slot.field} 가 없습니다(hotfix-map 과 DLL 이 다른 빌드).");
                        continue;
                    }

                    bindings.Add(new PatchBinding { Patch = method, BaseAssembly = baseAssembly, Slot = slotField, Description = assemblyName + ":" + slot.field + " ← " + target.FullName });
                }
            }

            return bindings;
        }

        private static string CompareSignature(MethodDefinition patch, MethodDefinition target)
        {
            List<string> expected = new List<string>();
            if (target.HasThis)
            {
                expected.Add(target.DeclaringType.FullName + (target.DeclaringType.IsValueType ? "&" : string.Empty));
            }

            for (int i = 0; i < target.Parameters.Count; i++)
            {
                expected.Add(HotfixCecil.StripModifiersThroughByRef(target.Parameters[i].ParameterType).FullName);
            }

            if (patch.Parameters.Count != expected.Count)
            {
                return $"인자 {patch.Parameters.Count} 개, 필요 {expected.Count} 개({string.Join(", ", expected)})";
            }

            for (int i = 0; i < expected.Count; i++)
            {
                string actual = HotfixCecil.StripModifiersThroughByRef(patch.Parameters[i].ParameterType).FullName;
                if (actual != expected[i])
                {
                    return $"{i + 1} 번째 인자 {actual}, 필요 {expected[i]}";
                }
            }

            string expectedReturn = HotfixCecil.StripModifiersThroughByRef(target.ReturnType).FullName;
            string actualReturn = HotfixCecil.StripModifiersThroughByRef(patch.ReturnType).FullName;
            return actualReturn == expectedReturn ? null : $"반환 {actualReturn}, 필요 {expectedReturn}";
        }

        private static List<MethodDefinition> FindOverloads(TypeDefinition type, string name, List<string> parameterTypes)
        {
            List<MethodDefinition> result = new List<MethodDefinition>();
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition method = type.Methods[i];
                if (method.Name != name)
                {
                    continue;
                }

                if (parameterTypes != null)
                {
                    if (method.Parameters.Count != parameterTypes.Count)
                    {
                        continue;
                    }

                    bool same = true;
                    for (int p = 0; p < parameterTypes.Count && same; p++)
                    {
                        same = HotfixCecil.StripModifiersThroughByRef(method.Parameters[p].ParameterType).FullName == parameterTypes[p];
                    }

                    if (!same)
                    {
                        continue;
                    }
                }

                result.Add(method);
            }

            return result;
        }

        private static List<string> ReadParameterTypes(CustomAttribute attribute)
        {
            for (int i = 0; i < attribute.Properties.Count; i++)
            {
                if (attribute.Properties[i].Name != "ParameterTypes")
                {
                    continue;
                }

                CustomAttributeArgument[] values = attribute.Properties[i].Argument.Value as CustomAttributeArgument[];
                if (values == null)
                {
                    return null;
                }

                List<string> names = new List<string>();
                for (int k = 0; k < values.Length; k++)
                {
                    names.Add((values[k].Value as TypeReference)?.FullName);
                }

                return names;
            }

            return null;
        }

        #endregion

        #region Private Helpers - Body

        private static void RewriteBody(MethodDefinition method, Dictionary<string, AssemblyDefinition> bases, HotfixMap map, HotfixPatchRewriteOptions options, HotfixPatchRewriteResult result)
        {
            MethodBody body = method.Body;
            ILProcessor il = body.GetILProcessor();
            ModuleDefinition module = method.Module;

            //== 본문 가운데에 명령어를 끼우므로 짧은 분기를 먼저 모두 긴 분기로 바꾸고, 끝나면 범위 안의 것을 다시 줄입니다(짧은 분기가 범위를 넘어 잘못된 곳으로 뛰지 않게).
            HotfixIl.ExpandBranches(body);

            //== 바꾸는 동안 목록이 바뀌므로 원래 명령어 목록을 복사해 돕니다.
            Instruction[] instructions = new Instruction[body.Instructions.Count];
            body.Instructions.CopyTo(instructions, 0);
            for (int i = 0; i < instructions.Length; i++)
            {
                Instruction instruction = instructions[i];
                string where = method.FullName;
                string error = CheckInstruction(instruction, module, options, bases);
                if (error != null)
                {
                    result.Errors.Add(error + " — " + where);
                    continue;
                }

                MemberReference member = instruction.Operand as MemberReference;
                if (member is FieldReference fieldReference)
                {
                    RewriteField(il, instruction, fieldReference, bases, map, result, where, module);
                }
                else if (member is MethodReference methodReference)
                {
                    RewriteMethod(il, instruction, methodReference, bases, map, result, where, module);
                }
                else if (member is TypeReference typeReference)
                {
                    CheckType(typeReference, bases, result, where);
                }
            }

            HotfixIl.Optimize(body);
        }

        private static void RewriteField(ILProcessor il, Instruction instruction, FieldReference reference, Dictionary<string, AssemblyDefinition> bases, HotfixMap map,
                                         HotfixPatchRewriteResult result, string where, ModuleDefinition module)
        {
            if (!TryResolveBase(reference.DeclaringType, bases, out TypeDefinition declaring, out string assemblyName))
            {
                return;
            }

            FieldDefinition field = FindField(declaring, reference.Name);
            if (field == null)
            {
                result.Errors.Add($"기준 빌드에 없는 필드 {reference.FullName} 를 씁니다({where}). 새 필드는 패치로 더할 수 없습니다.");
                return;
            }

            if (HotfixAccessRules.IsTypeVisibleToFriend(declaring) && HotfixAccessRules.IsMemberVisibleToFriend(field))
            {
                return;
            }

            MethodReference accessor = FindAccessor(bases[assemblyName], map, assemblyName, field.FullName, module, out string kind);
            if (accessor == null)
            {
                result.Errors.Add($"private 필드 {field.FullName} 의 접근 통로가 없습니다({where}). 통로는 주입한 메서드가 있는 타입에만, 설정한 통로 범위 안에서 생깁니다.");
                return;
            }

            //== volatile. 접두사는 바로 다음 필드 명령어에만 붙을 수 있어 통로 호출(call)로 바꾸면 잘못된 IL 이 됩니다.
            if (instruction.Previous != null && instruction.Previous.OpCode.Code == Code.Volatile)
            {
                result.Errors.Add($"volatile 필드 {field.FullName} 는 통로로 바꿀 수 없습니다({where}). Volatile.Read/Write 나 public 멤버를 쓰세요.");
                return;
            }

            TypeReference fieldType = module.ImportReference(field.FieldType);
            Code code = instruction.OpCode.Code;
            //== 구조체의 인스턴스 필드 읽기(ldfld)는 앞 명령어가 값 복사본을 올렸을 수 있어(통로는 ref self 를 받음) 주소인지 봅니다.
            //== stfld·ldflda 는 C# 컴파일러가 언제나 주소(ref)에 쓰므로 보지 않습니다(self._x = v 의 앞 명령어는 값 계산이라 볼 수도 없음).
            bool valueCopy = field.DeclaringType.IsValueType && !field.IsStatic && code == Code.Ldfld && !ProducesAddress(instruction.Previous, il.Body.Method);

            if (kind == "field-readonly")
            {
                //== readonly 필드 통로(R_)는 값을 돌려주는 getter 라 읽기만 바꿀 수 있습니다.
                if (code == Code.Ldfld || code == Code.Ldsfld)
                {
                    if (valueCopy)
                    {
                        result.Errors.Add($"구조체 값 복사본의 private 필드 {field.FullName} 는 통로로 바꿀 수 없습니다({where}). ref 로 받은 self 에서 쓰세요.");
                        return;
                    }

                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = accessor;
                    return;
                }

                //== readonly struct(또는 기본 타입) 필드의 멤버 호출: 컴파일러는 방어 복사 대신 ldflda 를 냅니다. 그 타입은 멤버가 상태를 바꿀 수 없으므로
                //== getter 가 돌려준 값 복사본의 주소(임시 지역 변수)로 바꿔도 뜻이 같습니다.
                if ((code == Code.Ldflda || code == Code.Ldsflda) && IsImmutableValueType(field.FieldType))
                {
                    VariableDefinition copy = new VariableDefinition(fieldType);
                    il.Body.Variables.Add(copy);
                    Instruction store = il.Create(OpCodes.Stloc, copy);
                    Instruction address = il.Create(OpCodes.Ldloca, copy);
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = accessor;
                    il.InsertAfter(instruction, store);
                    il.InsertAfter(store, address);
                    return;
                }

                result.Errors.Add($"readonly 필드 {field.FullName} 에 쓰거나 주소를 얻을 수 없습니다({where}).");
                return;
            }

            if (valueCopy)
            {
                result.Errors.Add($"구조체 값 복사본의 private 필드 {field.FullName} 는 통로로 바꿀 수 없습니다({where}). ref 로 받은 self 에서 쓰세요.");
                return;
            }

            switch (code)
            {
                case Code.Ldfld:
                case Code.Ldsfld:
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = accessor;
                    il.InsertAfter(instruction, il.Create(OpCodes.Ldobj, fieldType));
                    break;
                case Code.Ldflda:
                case Code.Ldsflda:
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = accessor;
                    break;
                case Code.Stfld:
                case Code.Stsfld:
                {
                    //== 스택: [obj?, value]. 값을 임시 변수에 두고 통로로 주소를 얻은 뒤 다시 씁니다. 원래 명령어 객체를 맨 앞에 두어 그리로 오는 분기가 그대로 맞습니다.
                    VariableDefinition temp = new VariableDefinition(fieldType);
                    il.Body.Variables.Add(temp);
                    Instruction call = il.Create(OpCodes.Call, accessor);
                    Instruction load = il.Create(OpCodes.Ldloc, temp);
                    Instruction store = il.Create(OpCodes.Stobj, fieldType);
                    instruction.OpCode = OpCodes.Stloc;
                    instruction.Operand = temp;
                    il.InsertAfter(instruction, call);
                    il.InsertAfter(call, load);
                    il.InsertAfter(load, store);
                    break;
                }
                default:
                    result.Errors.Add($"지원하지 않는 private 필드 접근 {instruction.OpCode} {field.FullName}({where}).");
                    break;
            }
        }

        private static void RewriteMethod(ILProcessor il, Instruction instruction, MethodReference reference, Dictionary<string, AssemblyDefinition> bases, HotfixMap map,
                                          HotfixPatchRewriteResult result, string where, ModuleDefinition module)
        {
            if (!TryResolveBase(reference.DeclaringType, bases, out TypeDefinition declaring, out string assemblyName))
            {
                return;
            }

            MethodDefinition method = FindMethod(declaring, reference);
            if (method == null)
            {
                result.Errors.Add($"기준 빌드에 없는 메서드 {reference.FullName} 를 부릅니다({where}). 새 메서드는 패치 타입 안에 두세요.");
                return;
            }

            //== HybridCLR 기준 빌드는 public 이거나 제네릭인 메서드만 직접 부릅니다. HybridCLR 가 public 이 아닌 비제네릭 메서드의 인터프리터 → AOT 브리지를 만들지 않아 실행 중 예외가 나기 때문입니다.
            bool hybridClr = map != null && map.hybridClr;
            bool directlyCallable = HotfixAccessRules.IsDirectlyCallable(method, hybridClr);
            if (HotfixAccessRules.IsTypeVisibleToFriend(declaring) && directlyCallable)
            {
                return;
            }

            Code code = instruction.OpCode.Code;
            if (code == Code.Ldftn || code == Code.Ldvirtftn)
            {
                result.Errors.Add($"통로로만 부를 수 있는 메서드 {method.FullName} 로 델리게이트를 만들 수 없습니다({where}). 람다로 감싸세요.");
                return;
            }

            //== 통로(M_)는 참조 타입이면 callvirt 로 부르므로, 가상 메서드를 call 로 부르는 base 호출(패치 안 파생 타입의 base.Foo())을 통로로 바꾸면
            //== 다시 파생 타입의 재정의로 가서 끝없이 되돌아옵니다. 바꾸지 않고 오류로 둡니다.
            if (code == Code.Call && method.IsVirtual && !method.IsConstructor)
            {
                result.Errors.Add($"가상 메서드 {method.FullName} 의 base 호출은 통로로 바꿀 수 없습니다({where}). 패치 타입이 기준 빌드 타입을 상속하지 않게 하세요.");
                return;
            }

            MethodReference accessor = FindAccessor(bases[assemblyName], map, assemblyName, method.FullName, module, out _);
            if (accessor == null)
            {
                result.Errors.Add(hybridClr && !method.IsPrivate
                    ? $"IL2CPP + HybridCLR 기준 빌드에서 public 이 아닌 비제네릭 메서드 {method.FullName} 는 접근 통로로만 부를 수 있는데 통로가 없습니다({where}). "
                      + "메서드 통로는 통로 범위가 FieldsAndMethods 이거나 타입에 [Hotfixable] 을 붙였을 때만 생깁니다(그 메서드를 public 으로 바꿔도 됨)."
                    : $"private 멤버 {method.FullName} 의 접근 통로가 없습니다({where}). 메서드 통로는 통로 범위가 FieldsAndMethods 이거나 타입에 [Hotfixable] 을 붙였을 때만 생깁니다.");
                return;
            }

            if (code == Code.Call || code == Code.Callvirt || code == Code.Newobj)
            {
                //== 인스턴스 호출의 this 가 통로의 첫 인자(self)가 되므로 스택 모양이 같습니다. constrained. 접두사가 붙은 callvirt 는 지원하지 않습니다.
                if (instruction.Previous != null && instruction.Previous.OpCode.Code == Code.Constrained)
                {
                    result.Errors.Add($"제약 호출(constrained.)로 private 멤버를 부를 수 없습니다: {method.FullName}({where}).");
                    return;
                }

                //== 생성자를 call 로 부르는 경우(구조체를 지역 변수·필드에 바로 만들기: ldloca; 인자…; call .ctor)는 스택에 대상 주소가 있고 반환이 없습니다.
                //== 생성자 통로(N_)는 새 값을 돌려주므로 call N_ 뒤에 stobj 로 그 주소에 씁니다. 클래스 생성자를 call 로 부르는 것(파생 생성자의 base 호출)은 바꿀 수 없습니다.
                if (code == Code.Call && method.IsConstructor)
                {
                    if (!declaring.IsValueType)
                    {
                        result.Errors.Add($"private 생성자 {method.FullName} 를 base 호출로 부를 수 없습니다({where}). 패치 타입이 기준 빌드 타입을 상속하지 않게 하세요.");
                        return;
                    }

                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = accessor;
                    il.InsertAfter(instruction, il.Create(OpCodes.Stobj, module.ImportReference(declaring)));
                    return;
                }

                instruction.OpCode = OpCodes.Call;
                instruction.Operand = accessor;
                return;
            }

            result.Errors.Add($"지원하지 않는 private 메서드 사용 {instruction.OpCode} {method.FullName}({where}).");
        }

        private static void CheckType(TypeReference reference, Dictionary<string, AssemblyDefinition> bases, HotfixPatchRewriteResult result, string where)
        {
            if (TryResolveBase(reference, bases, out TypeDefinition declaring, out _) && !HotfixAccessRules.IsTypeVisibleToFriend(declaring))
            {
                result.Errors.Add($"private 중첩 타입 {declaring.FullName} 를 직접 쓸 수 없습니다(형 변환, 배열, typeof 등)({where}).");
            }
        }

        //== readonly struct(IsReadOnlyAttribute)나 기본 타입·열거형이면 멤버가 상태를 바꿀 수 없습니다.
        private static bool IsImmutableValueType(TypeReference type)
        {
            if (type.IsPrimitive)
            {
                return true;
            }

            try
            {
                TypeDefinition definition = ResolveType(type, null);
                return definition != null && definition.IsValueType
                       && (definition.IsEnum || HotfixCecil.HasAttribute(definition, "System.Runtime.CompilerServices.IsReadOnlyAttribute"));
            }
            catch (Exception)
            {
                return false;
            }
        }

        //== 구조체 필드 접근 앞의 명령어가 주소(ref)를 올리는지. 값 복사본이면 통로(ref self 를 받음)로 바꿀 수 없습니다. dup 은 그 앞의 명령어가 올린 값을 복사하므로 앞을 봅니다.
        private static bool ProducesAddress(Instruction previous, MethodDefinition method)
        {
            while (previous != null && previous.OpCode.Code == Code.Dup)
            {
                previous = previous.Previous;
            }

            if (previous == null)
            {
                return false;
            }

            switch (previous.OpCode.Code)
            {
                case Code.Ldarga:
                case Code.Ldarga_S:
                case Code.Ldloca:
                case Code.Ldloca_S:
                case Code.Ldflda:
                case Code.Ldsflda:
                case Code.Ldelema:
                    return true;
                case Code.Ldarg_0:
                case Code.Ldarg_1:
                case Code.Ldarg_2:
                case Code.Ldarg_3:
                    return IsByRefArgument(method, previous.OpCode.Code - Code.Ldarg_0);
                case Code.Ldarg:
                case Code.Ldarg_S:
                    ParameterDefinition parameter = previous.Operand as ParameterDefinition;
                    return parameter != null && (parameter == method.Body.ThisParameter ? method.DeclaringType.IsValueType : parameter.ParameterType.IsByReference);
                case Code.Ldloc:
                case Code.Ldloc_S:
                    return (previous.Operand as VariableDefinition)?.VariableType.IsByReference == true;
                case Code.Ldloc_0:
                case Code.Ldloc_1:
                case Code.Ldloc_2:
                case Code.Ldloc_3:
                    int local = previous.OpCode.Code - Code.Ldloc_0;
                    return local < method.Body.Variables.Count && method.Body.Variables[local].VariableType.IsByReference;
                case Code.Call:
                case Code.Callvirt:
                    return (previous.Operand as MethodReference)?.ReturnType.IsByReference == true;
                default:
                    return false;
            }
        }

        private static bool IsByRefArgument(MethodDefinition method, int index)
        {
            if (method.HasThis)
            {
                if (index == 0)
                {
                    return method.DeclaringType.IsValueType;
                }

                index--;
            }

            return index < method.Parameters.Count && method.Parameters[index].ParameterType.IsByReference;
        }

        #endregion
    }
}
