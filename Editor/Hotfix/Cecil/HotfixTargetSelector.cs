using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>주입 후보 하나의 판단입니다.</summary>
    public sealed class HotfixCandidate
    {
        public HotfixCandidate(MethodDefinition method, bool selected, string reason)
        {
            Method = method;
            Selected = selected;
            Reason = reason;
        }

        public MethodDefinition Method { get; }

        /// <summary>주입할지.</summary>
        public bool Selected { get; }

        /// <summary>빼는 이유(Selected 가 false 일 때). Selected 인데 값이 있으면 주입은 하되 경고할 내용입니다(Burst 가 부르는 메서드에 [Hotfixable] 을 직접 붙임 등).</summary>
        public string Reason { get; }
    }

    /// <summary>
    /// 어셈블리에서 주입할 메서드를 고르는 규칙입니다. 결과는 결정적(메서드 전체 이름 순)이라 같은 소스는 언제나 같은 슬롯 번호를 받습니다.
    /// </summary>
    /// <remarks>
    /// <para><b>후보</b>: Explicit 모드면 [Hotfixable] 이 메서드·프로퍼티·타입(바깥 타입 포함)에 붙은 메서드. AssemblyWide 모드에서 [assembly: Hotfixable] 이 있거나
    /// ExtraAssemblies 에 적힌 어셈블리면 모든 메서드.</para>
    /// <para><b>판단 순서</b>: ① 하드 거부(어셈블리, 네임스페이스, 결제·인증 이름) — [Hotfixable] 로도 못 켬 ② [NoHotfix] ③ 기본 제외(Save·Network, OptIn 이면 통과)
    /// ④ 자동 제외(기술적으로 안전하게 주입할 수 없는 것). 후보가 아닌 메서드는 보고서에 넣지 않습니다.</para>
    /// <para><b>자동 제외 목록과 이유</b></para>
    /// <list type="bullet">
    /// <item>생성자·정적 생성자: 필드 초기화 전에 분기하면 객체가 반쯤 만들어진 상태로 남습니다.</item>
    /// <item>제네릭 메서드·제네릭 타입 멤버: 슬롯 하나가 모든 인스턴스화를 대신할 수 없습니다(v1 제외).</item>
    /// <item>컴파일러 생성 타입과 메서드(람다, 로컬 함수, async·코루틴 상태 기계, 이벤트 접근자): 이름이 빌드마다 바뀌어 패치가 가리킬 수 없습니다. 프로퍼티 접근자는 예외로 허용합니다.
    /// 판정은 [CompilerGenerated] 속성이나 '&lt;' 로 시작하는 이름입니다(제네릭 인터페이스의 명시적 구현 "NS.IFoo&lt;int&gt;.Bar" 는 이름 가운데 '&lt;' 가 있어도 사용자 코드).</item>
    /// <item>abstract·extern·인터페이스·본문 없음, 소멸자, [BurstCompile](Burst 가 IL 을 따로 컴파일함).</item>
    /// <item>[BurstCompile] 타입·메서드가 부르는 같은 어셈블리의 메서드(호출 그래프를 따라 전이적으로, 제네릭 인자·생성·지역 변수로 쓰인 같은 어셈블리 값 타입의 인터페이스 구현·Equals·GetHashCode·CompareTo·연산자 포함).
    /// Burst 는 그 메서드의 IL 도 함께 컴파일하는데, 주입한 분기(관리 델리게이트 슬롯)는 Burst 가 컴파일할 수 없어 빌드가 실패하기 때문입니다.
    /// 자동 주입과 타입에 붙인 [Hotfixable] 은 빼고 경고합니다. 메서드에 직접 붙인 [Hotfixable] 은 그대로 주입하되 경고하므로 Burst 가 부르는 메서드에는 붙이지 마세요.
    /// 다른 어셈블리의 헬퍼를 거쳐 다시 이 어셈블리를 부르는 경로는 따라가지 않습니다(범위 밖).</item>
    /// <item>포인터·함수 포인터·pinned 지역 변수·stackalloc(localloc), 가변 인자, ref 반환, TypedReference: 델리게이트로 안전하게 넘길 수 없습니다.</item>
    /// </list>
    /// </remarks>
    public static class HotfixTargetSelector
    {
        #region Constants

        public const string HotfixableAttribute = "Cocoa.Lib.Hotfix.HotfixableAttribute";
        public const string NoHotfixAttribute = "Cocoa.Lib.Hotfix.NoHotfixAttribute";
        private const string CompilerGeneratedAttribute = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";

        #endregion

        #region Public API

        /// <summary>어셈블리가 핫픽스 대상이 될 수 있는지(하드 거부 어셈블리가 아닌지).</summary>
        public static bool IsAssemblyDenied(string assemblyName, HotfixInjectionOptions options)
        {
            return HotfixInjectionOptions.MatchesName(assemblyName, options.HardDeniedAssemblies);
        }

        /// <summary>어셈블리 전체가 후보인지.</summary>
        public static bool IsAssemblyWide(AssemblyDefinition assembly, HotfixInjectionOptions options)
        {
            string name = assembly.Name.Name;
            if (HotfixInjectionOptions.MatchesName(name, options.ExtraAssemblies))
            {
                return true;
            }

            return options.Mode == HotfixInjectionMode.AssemblyWide && HasAttribute(assembly.CustomAttributes, HotfixableAttribute);
        }

        /// <summary>후보를 모두 판단해 전체 이름 순으로 돌려줍니다.</summary>
        public static List<HotfixCandidate> Select(AssemblyDefinition assembly, HotfixInjectionOptions options)
        {
            List<HotfixCandidate> result = new List<HotfixCandidate>();
            string assemblyName = assembly.Name.Name;
            bool assemblyDenied = IsAssemblyDenied(assemblyName, options);
            bool assemblyWide = !assemblyDenied && IsAssemblyWide(assembly, options);
            //== 직접 표시(Explicit) 모드에서도 계산합니다. 타입에 붙인 [Hotfixable] 로 Burst 가 부르는 메서드까지 주입되면 Burst 컴파일이 실패하기 때문입니다.
            HashSet<MethodDefinition> burstCallees = assemblyDenied ? null : FindBurstCallees(assembly.MainModule);
            bool assemblyDefaultExcluded = HotfixInjectionOptions.MatchesName(assemblyName, options.DefaultExcludedAssemblies)
                                           && !HotfixInjectionOptions.MatchesName(assemblyName, options.OptIn);

            foreach (TypeDefinition type in AllTypes(assembly.MainModule))
            {
                if (type.Name.StartsWith("__Hotfix", StringComparison.Ordinal) || type.Name == "<Module>")
                {
                    continue;
                }

                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    bool explicitTarget = IsExplicitlyMarked(method);
                    if (!assemblyWide && !explicitTarget)
                    {
                        continue;
                    }

                    string reason = Evaluate(method, options, assemblyDenied, assemblyDefaultExcluded);
                    if (reason == null && !explicitTarget)
                    {
                        reason = TrivialExclusion(method, options);
                    }

                    bool selected = reason == null;
                    if (reason == null && burstCallees != null && burstCallees.Contains(method))
                    {
                        if (!explicitTarget)
                        {
                            reason = "Burst 가 부르는 메서드(자동 주입)";
                            selected = false;
                        }
                        else if (!IsDirectlyMarked(method))
                        {
                            reason = "Burst 가 부르는 메서드(타입 표시 [Hotfixable])";
                            selected = false;
                        }
                        else
                        {
                            //== 메서드에 직접 붙인 표시는 개발자의 뜻으로 보고 주입하되, Burst 컴파일이 실패할 수 있다고 경고합니다.
                            reason = "Burst 가 부르는 메서드에 [Hotfixable] 을 직접 붙였습니다. 주입한 분기는 Burst 가 컴파일하지 못해 빌드가 실패할 수 있습니다";
                        }
                    }

                    result.Add(new HotfixCandidate(method, selected, reason));
                }
            }

            result.Sort((a, b) => string.CompareOrdinal(a.Method.FullName, b.Method.FullName));
            return result;
        }

        /// <summary>
        /// 메서드 하나를 판단합니다. 주입하면 null, 아니면 이유.
        /// </summary>
        public static string Evaluate(MethodDefinition method, HotfixInjectionOptions options, bool assemblyDenied, bool assemblyDefaultExcluded)
        {
            TypeDefinition type = method.DeclaringType;
            string ns = OuterNamespace(type);

            //== ① 하드 거부
            if (assemblyDenied)
            {
                return "금지 어셈블리";
            }

            if (HotfixInjectionOptions.MatchesNamespace(ns, options.HardDeniedNamespaces))
            {
                return "금지 네임스페이스 " + ns;
            }

            if (HotfixInjectionOptions.ContainsPattern(type.FullName, options.DeniedNamePatterns, out string matched)
                || HotfixInjectionOptions.ContainsPattern(method.Name, options.DeniedNamePatterns, out matched))
            {
                return "금지 이름(결제·인증) '" + matched + "'";
            }

            //== ② [NoHotfix]
            if (IsNoHotfix(method))
            {
                return "[NoHotfix]";
            }

            //== ③ 기본 제외
            if (assemblyDefaultExcluded
                || (HotfixInjectionOptions.MatchesNamespace(ns, options.DefaultExcludedNamespaces) && !HotfixInjectionOptions.MatchesNamespace(ns, options.OptIn)))
            {
                return "기본 제외(Save·Network, 설정 OptIn 으로 켬)";
            }

            //== ④ 자동 제외
            return TechnicalExclusion(method);
        }

        /// <summary>기술적으로 주입할 수 없는 이유. 없으면 null.</summary>
        public static string TechnicalExclusion(MethodDefinition method)
        {
            TypeDefinition type = method.DeclaringType;
            if (method.IsConstructor)
            {
                return method.IsStatic ? "정적 생성자" : "생성자";
            }

            if (method.HasGenericParameters || HasGenericOuter(type))
            {
                return "제네릭";
            }

            if (type.IsInterface)
            {
                return "인터페이스";
            }

            if (IsCompilerGeneratedType(type))
            {
                return "컴파일러 생성 타입";
            }

            bool isAccessor = method.IsGetter || method.IsSetter;
            if (!isAccessor && (HasAttribute(method.CustomAttributes, CompilerGeneratedAttribute) || IsGeneratedName(method.Name)))
            {
                return "컴파일러 생성 메서드";
            }

            if (method.IsAbstract || !method.HasBody || method.IsPInvokeImpl || method.IsInternalCall || method.IsRuntime)
            {
                return "본문 없음(abstract·extern)";
            }

            if (method.Name == "Finalize" && !method.IsStatic && method.Parameters.Count == 0)
            {
                return "소멸자";
            }

            if (HasAttributeNamed(method.CustomAttributes, "BurstCompileAttribute") || HasAttributeNamedOnTypeChain(type, "BurstCompileAttribute"))
            {
                return "[BurstCompile]";
            }

            if (method.CallingConvention == MethodCallingConvention.VarArg)
            {
                return "가변 인자(__arglist)";
            }

            //== virtual·인터페이스 메서드의 ref readonly 반환은 modreq(InAttribute) 로 감싸여 IsByReference 가 false 로 보이므로 수식자를 떼고 봅니다.
            if (StripModifiers(method.ReturnType).IsByReference)
            {
                return "ref 반환";
            }

            if (IsUnsafeType(method.ReturnType))
            {
                return "포인터 반환";
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                TypeReference parameterType = method.Parameters[i].ParameterType;
                TypeReference element = parameterType.IsByReference ? ((ByReferenceType)parameterType).ElementType : parameterType;
                if (IsUnsafeType(element) || element.FullName == "System.TypedReference" || element.FullName == "System.ArgIterator")
                {
                    return "포인터·특수 인자";
                }
            }

            MethodBody body = method.Body;
            for (int i = 0; i < body.Variables.Count; i++)
            {
                if (body.Variables[i].IsPinned || IsUnsafeType(body.Variables[i].VariableType))
                {
                    return "포인터·fixed";
                }
            }

            for (int i = 0; i < body.Instructions.Count; i++)
            {
                if (body.Instructions[i].OpCode.Code == Code.Localloc)
                {
                    return "stackalloc";
                }
            }

            return null;
        }

        /// <summary>
        /// 자동 주입에서만 빼는 단순 메서드. 자동 프로퍼티 접근자(백킹 필드만 읽고 씀)와 IL 이 MinMethodIlBytes 이하인 메서드는 패치할 일이 드물고, 분기를 넣으면 본문보다 커집니다.
        /// </summary>
        public static string TrivialExclusion(MethodDefinition method, HotfixInjectionOptions options)
        {
            if ((method.IsGetter || method.IsSetter) && HasAttribute(method.CustomAttributes, CompilerGeneratedAttribute))
            {
                return "자동 프로퍼티 접근자(자동 주입)";
            }

            if (options.MinMethodIlBytes > 0 && method.HasBody && HotfixIl.CodeSize(method.Body) <= options.MinMethodIlBytes)
            {
                return $"단순 메서드(IL {options.MinMethodIlBytes} 바이트 이하, 자동 주입)";
            }

            return null;
        }

        /// <summary>메서드나 그 프로퍼티에 [Hotfixable] 을 직접 붙였는지(타입·어셈블리 표시는 제외). 붙였는데 주입하지 못하면 경고하는 데 씁니다.</summary>
        public static bool IsDirectlyMarked(MethodDefinition method)
        {
            if (HasAttribute(method.CustomAttributes, HotfixableAttribute))
            {
                return true;
            }

            PropertyDefinition property = FindProperty(method);
            return property != null && HasAttribute(property.CustomAttributes, HotfixableAttribute);
        }

        /// <summary>타입(또는 바깥 타입)에 [Hotfixable] 이 붙었는지.</summary>
        public static bool IsTypeMarked(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                if (HasAttribute(current.CustomAttributes, HotfixableAttribute))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 접근 통로를 만들면 안 되는 멤버인지: [NoHotfix](멤버, 프로퍼티, 타입 사슬), 금지 이름(타입 전체 이름·멤버 이름), 하드 거부 네임스페이스. 이유 또는 null.
        /// </summary>
        public static string AccessorExclusion(IMemberDefinition member, TypeDefinition owner, HotfixInjectionOptions options)
        {
            if (HotfixInjectionOptions.MatchesNamespace(OuterNamespace(owner), options.HardDeniedNamespaces))
            {
                return "금지 네임스페이스";
            }

            if (HotfixInjectionOptions.ContainsPattern(owner.FullName, options.DeniedNamePatterns, out _)
                || HotfixInjectionOptions.ContainsPattern(member.Name, options.DeniedNamePatterns, out _))
            {
                return "금지 이름";
            }

            if (HasAttribute(member.CustomAttributes, NoHotfixAttribute))
            {
                return "[NoHotfix]";
            }

            if (member is MethodDefinition method)
            {
                PropertyDefinition property = FindProperty(method);
                if (property != null && HasAttribute(property.CustomAttributes, NoHotfixAttribute))
                {
                    return "[NoHotfix]";
                }
            }

            for (TypeDefinition type = owner; type != null; type = type.DeclaringType)
            {
                if (HasAttribute(type.CustomAttributes, NoHotfixAttribute))
                {
                    return "[NoHotfix]";
                }
            }

            return null;
        }

        /// <summary>모듈의 모든 타입(중첩 포함)을 정의 순서대로.</summary>
        public static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
        {
            Stack<TypeDefinition> stack = new Stack<TypeDefinition>();
            for (int i = module.Types.Count - 1; i >= 0; i--)
            {
                stack.Push(module.Types[i]);
            }

            while (stack.Count > 0)
            {
                TypeDefinition type = stack.Pop();
                yield return type;
                for (int i = type.NestedTypes.Count - 1; i >= 0; i--)
                {
                    stack.Push(type.NestedTypes[i]);
                }
            }
        }

        #endregion

        #region Internal API

        internal static bool HasAttribute(Mono.Collections.Generic.Collection<CustomAttribute> attributes, string fullName)
        {
            for (int i = 0; i < attributes.Count; i++)
            {
                if (attributes[i].AttributeType.FullName == fullName)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsCompilerGeneratedType(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                if (HasAttribute(current.CustomAttributes, CompilerGeneratedAttribute) || IsGeneratedName(current.Name))
                {
                    return true;
                }
            }

            return false;
        }

        //== 컴파일러가 만든 이름은 '<' 로 시작합니다(<>c, <Foo>d__1, <Foo>g__Local|0_0). 이름 가운데의 '<' 는 제네릭 인터페이스 명시적 구현(NS.IFoo<int>.Bar)일 수 있어 보지 않습니다.
        internal static bool IsGeneratedName(string name)
        {
            return !string.IsNullOrEmpty(name) && name[0] == '<';
        }

        internal static TypeReference StripModifiers(TypeReference type)
        {
            TypeReference current = type;
            while (current is IModifierType modifier)
            {
                current = modifier.ElementType;
            }

            return current;
        }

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

        #region Private Helpers

        private static bool IsExplicitlyMarked(MethodDefinition method)
        {
            if (HasAttribute(method.CustomAttributes, HotfixableAttribute))
            {
                return true;
            }

            PropertyDefinition property = FindProperty(method);
            if (property != null && HasAttribute(property.CustomAttributes, HotfixableAttribute))
            {
                return true;
            }

            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (HasAttribute(type.CustomAttributes, HotfixableAttribute))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsNoHotfix(MethodDefinition method)
        {
            if (HasAttribute(method.CustomAttributes, NoHotfixAttribute))
            {
                return true;
            }

            PropertyDefinition property = FindProperty(method);
            if (property != null && HasAttribute(property.CustomAttributes, NoHotfixAttribute))
            {
                return true;
            }

            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (HasAttribute(type.CustomAttributes, NoHotfixAttribute))
                {
                    return true;
                }
            }

            return false;
        }

        private static PropertyDefinition FindProperty(MethodDefinition method)
        {
            if (!method.IsGetter && !method.IsSetter)
            {
                return null;
            }

            TypeDefinition type = method.DeclaringType;
            for (int i = 0; i < type.Properties.Count; i++)
            {
                PropertyDefinition property = type.Properties[i];
                if (property.GetMethod == method || property.SetMethod == method)
                {
                    return property;
                }
            }

            return null;
        }

        private static string OuterNamespace(TypeDefinition type)
        {
            TypeDefinition current = type;
            while (current.DeclaringType != null)
            {
                current = current.DeclaringType;
            }

            return current.Namespace ?? string.Empty;
        }

        private static bool HasGenericOuter(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                if (current.HasGenericParameters)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasAttributeNamed(Mono.Collections.Generic.Collection<CustomAttribute> attributes, string name)
        {
            for (int i = 0; i < attributes.Count; i++)
            {
                if (attributes[i].AttributeType.Name == name)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasAttributeNamedOnTypeChain(TypeDefinition type, string name)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                if (HasAttributeNamed(current.CustomAttributes, name))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsUnsafeType(TypeReference type)
        {
            for (TypeReference current = type; current != null;)
            {
                if (current.IsPointer || current.IsFunctionPointer || current.IsPinned)
                {
                    return true;
                }

                if (current is TypeSpecification specification)
                {
                    if (current is GenericInstanceType generic)
                    {
                        for (int i = 0; i < generic.GenericArguments.Count; i++)
                        {
                            if (IsUnsafeType(generic.GenericArguments[i]))
                            {
                                return true;
                            }
                        }
                    }

                    current = specification.ElementType;
                    continue;
                }

                return false;
            }

            return false;
        }

        #endregion
    }
}
