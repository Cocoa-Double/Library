using System.Collections.Generic;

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
}
