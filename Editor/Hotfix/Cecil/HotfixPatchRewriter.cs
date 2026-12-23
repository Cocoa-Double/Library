using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>패치 재작성 규칙입니다.</summary>
    /// <remarks>
    /// 호출·필드·타입 참조는 "네임스페이스.타입::멤버" 문자열로 봅니다(타입 참조는 타입 전체 이름). 접두사 규칙(<see cref="ForbiddenPrefixes"/>)은 네임스페이스·타입 단위로,
    /// 정확한 규칙(<see cref="ForbiddenMembers"/>)은 멤버 하나 단위로 막습니다. System.Type 처럼 일부만 위험한 타입은 정확한 규칙을 씁니다(typeof 가 부르는 GetTypeFromHandle 은 허용).
    /// 접두사 규칙과 금지 이름은 호출 대상만이 아니라 그 호출·필드·타입 참조에 나오는 모든 타입(제네릭 인자, 필드 타입, 반환·매개변수 타입, 배열·ref·포인터 안쪽)과
    /// 패치의 지역 변수·필드·메서드 시그니처 타입에도 적용합니다(new Lazy&lt;금지 타입&gt;() 처럼 타입 인자로 금지 코드를 부르게 하는 우회 방지).
    /// 다만 게임 코드나 Unity API(Object.Destroy, enabled 등)를 거쳐 금지 대상에 간접으로 영향을 주는 것은 막지 못합니다.
    /// </remarks>
    public sealed class HotfixPatchRewriteOptions
    {
        /// <summary>
        /// 패치에서 부를 수 없는 네임스페이스·타입·멤버의 앞부분. 걸리면 빌드가 실패하고 서명하지 않습니다.
        /// </summary>
        public List<string> ForbiddenPrefixes = new List<string>
        {
            "System.Reflection.", "System.Runtime.CompilerServices.Unsafe", "System.Linq.Expressions.",
            "System.Runtime.InteropServices.Marshal::", "System.Runtime.InteropServices.NativeLibrary", "System.Runtime.InteropServices.ComTypes.",
            "System.Runtime.Serialization.", "System.ComponentModel.TypeDescriptor", "System.ComponentModel.PropertyDescriptor",
            "System.AppDomain", "System.Activator::", "System.Runtime.Loader.",
            "System.Net.", "System.Diagnostics.Process", "System.IO.Pipes.",
            "UnityEngine.Purchasing.", "UnityEngine.Networking.", "UnityEngine.WWW", "UnityEngine.Application::OpenURL", "UnityEngine.AndroidJ",
            "Unity.Collections.LowLevel.Unsafe.",

            //== dynamic(런타임 바인더)은 이름 문자열로 멤버를 찾아 불러 금지 규칙을 모두 우회합니다.
            "Microsoft.CSharp.", "System.Runtime.CompilerServices.CallSite", "System.Dynamic.",

            //== 임의 메모리를 Span 으로 여는 API(스택·힙 범위 밖 읽기·쓰기).
            "System.Runtime.InteropServices.MemoryMarshal", "System.Runtime.InteropServices.CollectionsMarshal",

            "Cocoa.Lib.Ads.", "Cocoa.Lib.Security.", "Cocoa.Lib.Patch.", "Cocoa.Lib.Hotfix.", "Cocoa.Lib.Network.",

            //== 서드파티 광고·결제·인증 SDK. 그 밖의 SDK 는 설정 "추가 금지 호출" 에 네임스페이스를 적으세요.
            "MaxSdk", "GoogleMobileAds.", "UnityEngine.Advertisements.", "IronSource", "Unity.Services.LevelPlay", "Facebook.Unity",
            "Google.Play.Billing", "GooglePlayGames", "Firebase.Auth", "AppleAuth"
        };

        /// <summary>
        /// 패치에서 부를 수 없는 멤버("타입 전체 이름::멤버 이름", 정확히 일치). 리플렉션으로 이어지는 System.Type·System.Delegate 의 멤버들입니다.
        /// </summary>
        public List<string> ForbiddenMembers = new List<string>
        {
            "System.Delegate::get_Method", "System.Delegate::DynamicInvoke", "System.Delegate::CreateDelegate", "System.Delegate::get_Target",
            "System.MulticastDelegate::GetInvocationList",
            "System.Type::get_Assembly", "System.Type::get_Module", "System.Type::GetType", "System.Type::InvokeMember",
            "System.Type::GetConstructor", "System.Type::GetConstructors", "System.Type::GetMethod", "System.Type::GetMethods",
            "System.Type::GetField", "System.Type::GetFields", "System.Type::GetProperty", "System.Type::GetProperties",
            "System.Type::GetMember", "System.Type::GetMembers", "System.Type::GetEvent", "System.Type::GetEvents",
            "System.Type::GetInterface", "System.Type::GetInterfaces", "System.Type::GetNestedType", "System.Type::GetNestedTypes",
            "System.Type::GetDefaultMembers", "System.Type::FindMembers", "System.Type::GetTypeFromProgID", "System.Type::GetTypeFromCLSID",
            "System.Type::get_TypeHandle", "System.Type::GetTypeHandle",

            //== 생성자 없이 객체를 만드는 API(불변식·생성자 검사 우회).
            "System.Runtime.CompilerServices.RuntimeHelpers::GetUninitializedObject",

            //== 스레드는 만들기·시작·중단만 막습니다(Thread.Sleep, CurrentThread 같은 조회는 허용).
            "System.Threading.Thread::.ctor", "System.Threading.Thread::Start", "System.Threading.Thread::Abort", "System.Threading.Thread::Interrupt",
            "System.Threading.Thread::Suspend", "System.Threading.Thread::Resume",

            //== 포인터·핸들 변환 계열(GCHandle 의 일반 Alloc/Free/Target 은 허용).
            "System.Runtime.InteropServices.GCHandle::FromIntPtr", "System.Runtime.InteropServices.GCHandle::ToIntPtr",
            "System.Runtime.InteropServices.GCHandle::op_Explicit", "System.Runtime.InteropServices.GCHandle::AddrOfPinnedObject",

            //== 이름 문자열로 메서드를 찾아 부르는 Unity API(금지 이름·검사를 문자열로 우회할 수 있음). 문자열 인자 StartCoroutine/StopCoroutine 은 별도 규칙.
            "UnityEngine.Component::SendMessage", "UnityEngine.Component::SendMessageUpwards", "UnityEngine.Component::BroadcastMessage",
            "UnityEngine.GameObject::SendMessage", "UnityEngine.GameObject::SendMessageUpwards", "UnityEngine.GameObject::BroadcastMessage",
            "UnityEngine.MonoBehaviour::Invoke", "UnityEngine.MonoBehaviour::InvokeRepeating"
        };

        /// <summary>예외로 허용하는 접두사(금지 규칙보다 우선). 패치 속성과 컴파일러가 만드는 비동기·반복기 코드처럼 꼭 필요한 것.</summary>
        public List<string> AllowedPrefixes = new List<string>
        {
            "Cocoa.Lib.Hotfix.HotfixPatchAttribute", "Cocoa.Lib.Hotfix.NoHotfixAttribute",
            "System.Runtime.CompilerServices.AsyncTaskMethodBuilder", "System.Runtime.CompilerServices.AsyncVoidMethodBuilder",
            "System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1", "System.Runtime.CompilerServices.TaskAwaiter",
            "System.Runtime.CompilerServices.IAsyncStateMachine", "System.Runtime.CompilerServices.RuntimeHelpers::InitializeArray",
            "System.Runtime.CompilerServices.CompilerGeneratedAttribute", "System.Runtime.CompilerServices.IteratorStateMachineAttribute",
            "System.Runtime.CompilerServices.AsyncStateMachineAttribute", "System.Runtime.CompilerServices.YieldAwaitable",
            "System.Runtime.CompilerServices.ConfiguredTaskAwaitable", "System.Runtime.CompilerServices.IsReadOnlyAttribute",

            //== typeof(X).Name(로그용 이름 읽기)은 MemberInfo::get_Name 으로 컴파일됩니다. 이름만 돌려주므로 허용합니다.
            "System.Reflection.MemberInfo::get_Name",

            //== 속성 읽기(GetCustomAttribute<T> 계열)는 메타데이터 조회라 허용합니다.
            "System.Reflection.CustomAttributeExtensions::GetCustomAttribute", "System.Reflection.CustomAttributeExtensions::IsDefined",
            "System.Attribute::GetCustomAttribute", "System.Attribute::IsDefined"
        };

        /// <summary>
        /// 결제·인증 이름(부분 일치). 패치 밖의 타입 이름(선언 타입부터 바깥 타입까지, 네임스페이스 제외)이나 메서드·필드 이름에 들어 있으면 부를 수 없습니다(네임스페이스 이름만으로 과하게 막지 않게).
        /// 주입기의 DeniedNamePatterns 와 같은 목록을 넘기지만 보는 범위는 다릅니다: 주입기는 네임스페이스를 포함한 타입 전체 이름을 보고(더 넓게 제외), 재작성기는 네임스페이스를 보지 않습니다.
        /// </summary>
        public List<string> DeniedNamePatterns = new List<string>();

        /// <summary>
        /// IL2CPP + HybridCLR 기준 빌드용 검사(서명 직전 Inspect). 켜면 기준 빌드의 public 이 아닌 비제네릭 메서드·생성자를 직접 부르는 호출을 거부합니다(HybridCLR 는 그런 메서드의
        /// 인터프리터 → AOT 브리지를 만들지 않음, <see cref="HotfixAccessRules.IsDirectlyCallable"/>). 재작성(Rewrite)은 HotfixMap.hybridClr 로 같은 규칙을 씁니다.
        /// </summary>
        public bool HybridClr;

        /// <summary>패치 하나(DLL)에 담을 수 있는 패치 메서드 수 상한. 0 이면 제한 없음.</summary>
        public int MaxPatchMethods = 50;
    }

    /// <summary>재작성 결과입니다. 오류가 하나라도 있으면 서명하지 않습니다.</summary>
    public sealed class HotfixPatchRewriteResult
    {
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();

        /// <summary>대입할 슬롯(어셈블리 이름 + 슬롯 필드 + 원본 메서드).</summary>
        public readonly List<string> Patched = new List<string>();

        public bool Success
        {
            get { return Errors.Count == 0; }
        }

        public override string ToString()
        {
            return Success ? $"성공: 슬롯 {Patched.Count} 개" : "실패:\n- " + string.Join("\n- ", Errors);
        }
    }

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
    public static class HotfixPatchRewriter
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
                    CustomAttribute attribute = FindAttribute(method, PatchAttribute);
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
                expected.Add(Strip(target.Parameters[i].ParameterType).FullName);
            }

            if (patch.Parameters.Count != expected.Count)
            {
                return $"인자 {patch.Parameters.Count} 개, 필요 {expected.Count} 개({string.Join(", ", expected)})";
            }

            for (int i = 0; i < expected.Count; i++)
            {
                string actual = Strip(patch.Parameters[i].ParameterType).FullName;
                if (actual != expected[i])
                {
                    return $"{i + 1} 번째 인자 {actual}, 필요 {expected[i]}";
                }
            }

            string expectedReturn = Strip(target.ReturnType).FullName;
            string actualReturn = Strip(patch.ReturnType).FullName;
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
                        same = Strip(method.Parameters[p].ParameterType).FullName == parameterTypes[p];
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
                       && (definition.IsEnum || HotfixTargetSelector.HasAttribute(definition.CustomAttributes, "System.Runtime.CompilerServices.IsReadOnlyAttribute"));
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
                if (Substitute(invoke.Parameters[i].ParameterType, closed) != Strip(target.Parameters[i].ParameterType).FullName)
                {
                    return $"패치 메서드 {target.FullName} 의 {i + 1} 번째 인자가 슬롯 델리게이트와 다릅니다";
                }
            }

            return Substitute(invoke.ReturnType, closed) == Strip(target.ReturnType).FullName ? null : $"패치 메서드 {target.FullName} 의 반환 타입이 슬롯 델리게이트와 다릅니다";
        }

        //== 열린 델리게이트(Func`2 의 !0, !1)의 제네릭 매개변수를 닫힌 인자로 바꾼 전체 이름.
        private static string Substitute(TypeReference type, GenericInstanceType closed)
        {
            TypeReference stripped = Strip(type);
            if (stripped is GenericParameter parameter && closed != null && parameter.Position < closed.GenericArguments.Count)
            {
                return Strip(closed.GenericArguments[parameter.Position]).FullName;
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

        #region Private Helpers - Lookup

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

        private static Dictionary<string, AssemblyDefinition> ToDictionary(IList<AssemblyDefinition> assemblies)
        {
            Dictionary<string, AssemblyDefinition> result = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);
            for (int i = 0; assemblies != null && i < assemblies.Count; i++)
            {
                result[assemblies[i].Name.Name] = assemblies[i];
            }

            return result;
        }

        //== 메서드 정의를 찾습니다. 기준 빌드 어셈블리는 이름으로 직접(메모리에만 있어 해석기가 모를 수 있음), 그 밖은 패치를 읽은 해석기로. 못 찾으면 null.
        private static MethodDefinition ResolveMethod(MethodReference method, IDictionary<string, AssemblyDefinition> bases)
        {
            MethodReference element = method.GetElementMethod();
            if (element is MethodDefinition definition)
            {
                return definition;
            }

            if (bases != null)
            {
                string scope = ScopeName(element.DeclaringType);
                if (scope != null && bases.TryGetValue(scope, out AssemblyDefinition assembly))
                {
                    TypeDefinition type = assembly.MainModule.GetType(element.DeclaringType.GetElementType().FullName);
                    return type != null ? FindMethod(type, element) : null;
                }
            }

            try
            {
                MethodDefinition resolved = element.Resolve();
                if (resolved != null)
                {
                    return resolved;
                }
            }
            catch (Exception)
            {
                //== 아래 런타임 폴더에서 다시 찾습니다.
            }

            try
            {
                return RuntimeMetadata().Resolve(element);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static TypeDefinition ResolveType(TypeReference type, IDictionary<string, AssemblyDefinition> bases)
        {
            TypeReference element = type.GetElementType();
            if (element is TypeDefinition definition)
            {
                return definition;
            }

            string scope = ScopeName(element);
            if (bases != null && scope != null && bases.TryGetValue(scope, out AssemblyDefinition assembly))
            {
                return assembly.MainModule.GetType(element.FullName);
            }

            try
            {
                TypeDefinition resolved = element.Resolve();
                if (resolved != null)
                {
                    return resolved;
                }
            }
            catch (Exception)
            {
                //== 아래 런타임 폴더에서 다시 찾습니다.
            }

            try
            {
                return RuntimeMetadata().Resolve(element);
            }
            catch (Exception)
            {
                return null;
            }
        }

        //== Unity 패키지의 Mono.Cecil(netstandard 빌드)은 .NET Framework 용 빌드와 달리 GAC·프레임워크 폴더를 스스로 찾지 않습니다. 그래서 검색 폴더에
        //== 런타임 라이브러리가 없는 해석기(기준 빌드 폴더만 넣은 해석기, 메모리에서 만든 모듈의 기본 해석기)로는 mscorlib·System·netstandard 의 타입을 찾지 못해
        //== 모든 패치가 "호출 대상을 찾지 못했습니다" 로 거부됩니다. 모듈의 해석기로 못 찾으면 에디터 런타임의 라이브러리 폴더(와 Facades)에서 한 번 더 찾습니다.
        //== 여기서 찾는 정의는 금지 규칙·시그니처 검사에만 쓰며 패치에 넣지 않습니다.
        private static MetadataResolver RuntimeMetadata()
        {
            lock (RuntimeLock)
            {
                if (_runtimeMetadata == null)
                {
                    DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
                    HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Type[] anchors = { typeof(object), typeof(Uri), typeof(System.Linq.Enumerable) };
                    for (int i = 0; i < anchors.Length; i++)
                    {
                        string location = anchors[i].Assembly.Location;
                        string directory = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
                        if (string.IsNullOrEmpty(directory) || !added.Add(directory))
                        {
                            continue;
                        }

                        resolver.AddSearchDirectory(directory);
                        string facades = Path.Combine(directory, "Facades");
                        if (Directory.Exists(facades) && added.Add(facades))
                        {
                            resolver.AddSearchDirectory(facades);
                        }
                    }

                    _runtimeMetadata = new MetadataResolver(resolver);
                }

                return _runtimeMetadata;
            }
        }

        private static bool TryResolveBase(TypeReference reference, Dictionary<string, AssemblyDefinition> bases, out TypeDefinition definition, out string assemblyName)
        {
            definition = null;
            assemblyName = null;
            if (reference == null || reference is GenericParameter)
            {
                return false;
            }

            TypeReference element = reference.GetElementType();
            assemblyName = ScopeName(element);
            if (assemblyName == null || !bases.TryGetValue(assemblyName, out AssemblyDefinition assembly))
            {
                return false;
            }

            definition = assembly.MainModule.GetType(element.FullName);
            return definition != null;
        }

        private static string ScopeName(TypeReference type)
        {
            TypeReference current = type;
            while (current.DeclaringType != null)
            {
                current = current.DeclaringType;
            }

            IMetadataScope scope = current.Scope;
            if (scope is AssemblyNameReference reference)
            {
                return reference.Name;
            }

            if (scope is ModuleDefinition module)
            {
                return module.Assembly?.Name.Name;
            }

            return null;
        }

        private static MethodReference FindAccessor(AssemblyDefinition baseAssembly, HotfixMap map, string assemblyName, string memberFullName, ModuleDefinition module, out string kind)
        {
            kind = null;
            HotfixMapAssembly mapAssembly = map?.FindAssembly(assemblyName);
            if (mapAssembly == null)
            {
                return null;
            }

            for (int i = 0; i < mapAssembly.accessors.Count; i++)
            {
                HotfixMapAccessor entry = mapAssembly.accessors[i];
                if (entry.member != memberFullName)
                {
                    continue;
                }

                TypeDefinition host = baseAssembly.MainModule.GetType(entry.host);
                if (host == null)
                {
                    return null;
                }

                for (int m = 0; m < host.Methods.Count; m++)
                {
                    if (host.Methods[m].Name == entry.accessor)
                    {
                        kind = entry.kind;
                        return module.ImportReference(host.Methods[m]);
                    }
                }
            }

            return null;
        }

        private static HotfixMapSlot FindSlot(HotfixMapAssembly assembly, string methodFullName)
        {
            for (int i = 0; i < assembly.slots.Count; i++)
            {
                if (assembly.slots[i].method == methodFullName)
                {
                    return assembly.slots[i];
                }
            }

            return null;
        }

        private static FieldDefinition FindField(TypeDefinition type, string name)
        {
            for (int i = 0; i < type.Fields.Count; i++)
            {
                if (type.Fields[i].Name == name)
                {
                    return type.Fields[i];
                }
            }

            return null;
        }

        private static MethodDefinition FindMethod(TypeDefinition type, MethodReference reference)
        {
            //== 제네릭 메서드 인스턴스(Echo<int>)는 열린 참조(Echo<U>)로 비교합니다.
            reference = reference.GetElementMethod();
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition candidate = type.Methods[i];
                if (candidate.Name != reference.Name || candidate.Parameters.Count != reference.Parameters.Count || candidate.HasThis != reference.HasThis
                    || candidate.GenericParameters.Count != reference.GenericParameters.Count)
                {
                    continue;
                }

                //== 정의는 제네릭 매개변수를 이름(T)으로, 참조(MemberRef 서명)는 위치(!0, !!0)로 적습니다. 둘 다 위치로 맞춘 서명 이름으로 비교합니다.
                bool same = SignatureName(candidate.ReturnType) == SignatureName(reference.ReturnType);
                for (int p = 0; p < candidate.Parameters.Count && same; p++)
                {
                    same = SignatureName(candidate.Parameters[p].ParameterType) == SignatureName(reference.Parameters[p].ParameterType);
                }

                if (same)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static CustomAttribute FindAttribute(MethodDefinition method, string fullName)
        {
            for (int i = 0; i < method.CustomAttributes.Count; i++)
            {
                if (method.CustomAttributes[i].AttributeType.FullName == fullName)
                {
                    return method.CustomAttributes[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 서명 비교용 타입 이름. 수정자는 빼고, 제네릭 매개변수는 위치로(타입 것은 !n, 메서드 것은 !!n), byref·포인터·배열·제네릭 인스턴스는 안쪽까지 같은 규칙으로 적습니다.
        /// 정의(T)와 컴파일러가 낸 참조(!0)를 같은 이름으로 맞춥니다.
        /// </summary>
        public static string SignatureName(TypeReference type)
        {
            TypeReference current = Strip(type);
            while (current is IModifierType modifier)
            {
                current = modifier.ElementType;
            }

            if (current is GenericParameter parameter)
            {
                return (parameter.Type == GenericParameterType.Method ? "!!" : "!") + parameter.Position.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (current is ByReferenceType byReference)
            {
                return SignatureName(byReference.ElementType) + "&";
            }

            if (current is PointerType pointer)
            {
                return SignatureName(pointer.ElementType) + "*";
            }

            if (current is PinnedType pinned)
            {
                return SignatureName(pinned.ElementType);
            }

            if (current is ArrayType array)
            {
                return SignatureName(array.ElementType) + (array.IsVector ? "[]" : "[" + new string(',', array.Rank - 1) + "]");
            }

            if (current is GenericInstanceType instance)
            {
                System.Text.StringBuilder builder = new System.Text.StringBuilder(SignatureName(instance.ElementType)).Append('<');
                for (int i = 0; i < instance.GenericArguments.Count; i++)
                {
                    builder.Append(i > 0 ? "," : string.Empty).Append(SignatureName(instance.GenericArguments[i]));
                }

                return builder.Append('>').ToString();
            }

            return current?.FullName;
        }

        private static TypeReference Strip(TypeReference type)
        {
            TypeReference current = type;
            while (current is IModifierType modifier)
            {
                current = modifier.ElementType;
            }

            if (current is ByReferenceType byReference && byReference.ElementType is IModifierType)
            {
                return new ByReferenceType(Strip(byReference.ElementType));
            }

            return current;
        }

        #endregion
    }
}
