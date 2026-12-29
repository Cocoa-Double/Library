using System;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 출시 후 서명된 패치로 바꿀 수 있게 할 함수에 붙입니다. 빌드 때 IL 주입기가 함수 시작에 "패치가 있으면 패치를 부르고 끝" 분기를 넣습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 메서드, 프로퍼티(두 접근자 모두), 클래스·구조체(그 안의 모든 메서드)에 붙입니다. 어셈블리에 붙이면([assembly: Hotfixable]) 그 어셈블리가 핫픽스를 허용한다는 표시이며,
    /// 프로젝트 설정 Hotfix 의 "모든 함수 자동 주입"(AutoInjectAll)을 켰을 때만 어셈블리 전체가 대상이 됩니다(켜지 않으면 [Hotfixable] 이 붙은 함수만).
    /// </para>
    /// <para>
    /// 생성자, 정적 생성자, 제네릭 메서드와 제네릭 타입의 멤버, 컴파일러가 만든 타입(람다, async·코루틴 상태 기계), abstract·extern·인터페이스 메서드,
    /// [BurstCompile] 이 붙은 것, 포인터·stackalloc 을 쓰는 것은 붙여도 주입하지 않고 Injection Report 에 이유를 남깁니다.
    /// async 메서드와 IEnumerator 메서드는 시작 메서드만 통째로 바뀝니다(상태 기계 안쪽은 주입하지 않음).
    /// </para>
    /// <para>
    /// 결제·광고·인증·저장 암호화처럼 바뀌면 안 되는 코드는 [NoHotfix] 를 붙이세요. CocoaLib 의 Security·Ads 와 설정의 금지 이름 목록(결제·인증)은 이 속성으로도 켜지지 않습니다.
    /// </para>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Assembly, Inherited = false, AllowMultiple = false)]
    public sealed class HotfixableAttribute : Attribute
    {
    }

    /// <summary>
    /// 핫픽스 주입에서 뺄 함수, 프로퍼티, 타입에 붙입니다. [Hotfixable] 과 자동 주입보다 우선합니다.
    /// 필드·메서드에 붙이면 패치용 private 접근 통로(T/__HotfixAccess)도 만들지 않아, 패치가 그 멤버를 읽거나 쓸 수 없습니다(결제 상태, 암호화 키 등).
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Constructor | AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NoHotfixAttribute : Attribute
    {
    }

    /// <summary>
    /// 패치 소스(기본 프로젝트 루트의 HotfixPatches — Assets 밖이라 게임 코드로 컴파일되지 않음)의 정적 메서드에 붙여 어떤 원본 함수를 바꿀지 정합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 패치 메서드의 시그니처는 원본과 같되, 인스턴스 메서드면 첫 인자로 그 인스턴스(self)를 받습니다. 구조체 인스턴스 메서드면 첫 인자가 ref 입니다.
    /// 프로퍼티는 접근자 이름("get_Hp", "set_Hp")을 씁니다. 같은 이름의 오버로드가 여럿이면 ParameterTypes 로 고릅니다.
    /// </para>
    /// <code>
    /// public static class Fixes
    /// {
    ///     [HotfixPatch(typeof(Player), nameof(Player.TakeDamage))]
    ///     private static void TakeDamage(Player self, int damage)
    ///     {
    ///         self._hp = Math.Max(0, self._hp - damage);   // private 멤버도 씀(패치 빌더가 접근 통로로 바꿈)
    ///     }
    /// }
    /// </code>
    /// </remarks>
    [AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
    public sealed class HotfixPatchAttribute : Attribute
    {
        public HotfixPatchAttribute(Type targetType, string methodName)
        {
            TargetType = targetType;
            MethodName = methodName;
        }

        /// <summary>원본 함수가 있는 타입.</summary>
        public Type TargetType { get; }

        /// <summary>원본 함수 이름(프로퍼티는 get_X / set_X).</summary>
        public string MethodName { get; }

        /// <summary>오버로드를 고를 원본의 인자 타입 목록(self 제외). 비우면 이름이 하나뿐이어야 합니다.</summary>
        public Type[] ParameterTypes { get; set; }
    }

    /// <summary>
    /// 주입기와 패치 빌더가 만드는 생성 타입의 이름입니다. 런타임, 에디터, 테스트가 같은 값을 씁니다.
    /// </summary>
    public static class HotfixNames
    {
        /// <summary>대상 어셈블리마다 생기는 슬롯 클래스(전역 네임스페이스, internal). 메서드마다 정적 델리게이트 필드 하나.</summary>
        public const string SlotsType = "__HotfixSlots";

        /// <summary>대상 타입마다 그 안에 생기는 private 멤버 접근 통로 중첩 클래스(internal static). private 은 선언 타입 안에서만 접근할 수 있어 타입마다 둡니다.</summary>
        public const string AccessType = "__HotfixAccess";

        /// <summary>주입이 끝난 어셈블리 표시 타입. 있으면 다시 주입하지 않습니다(Bee 증분 빌드의 이중 주입 방지).</summary>
        public const string InjectedMarkerType = "__HotfixInjected";

        /// <summary>
        /// HybridCLR 를 켠 IL2CPP 빌드에서 주입했다는 표시 타입. HybridCLR 실행기는 이 표시가 있는 빌드에서만 패치를 올립니다
        /// (HybridCLR 를 끈 채 빌드해 libil2cpp 에 인터프리터가 없는 빌드에서 HybridCLR 의 내부 호출을 부르지 않게).
        /// </summary>
        public const string HybridClrMarkerType = "__HotfixHybridClr";

        /// <summary>슬롯 클래스의 빌드 ID 상수 필드.</summary>
        public const string BuildIdField = "BuildId";

        /// <summary>슬롯 클래스의 빌드 ID 를 돌려주는 정적 메서드(IL 에서 상수 필드를 읽을 수 없어 따로 둠).</summary>
        public const string BuildIdMethod = "GetBuildId";

        /// <summary>패치 DLL 의 어셈블리 이름. 대상 어셈블리에 [InternalsVisibleTo] 로 들어가 internal 멤버를 직접 씁니다.</summary>
        public const string PatchAssemblyName = "CocoaHotfixPatch";

        /// <summary>패치 빌더가 만드는 진입 타입(전역 네임스페이스).</summary>
        public const string PatchEntryType = "CocoaHotfixPatchEntry";

        /// <summary>진입 메서드. public static int Apply(): 대입한 슬롯 수, 빌드가 다르면 -1(아무것도 대입하지 않음).</summary>
        public const string PatchEntryMethod = "Apply";

        /// <summary>원본 본문 복사본 이름 접미사(설정 GenerateOriginalCopy, 기본 끔).</summary>
        public const string OriginalSuffix = "__orig";

        /// <summary>
        /// AOT 메타데이터 보충 code 항목 id 의 접두사("aotmeta.mscorlib" 처럼 뒤에 어셈블리 이름). IL2CPP + HybridCLR 에서 패치가 AOT 에 없는 제네릭 조합을 쓸 때,
        /// 패치를 올리기 전에 그 제네릭 정의가 든 AOT 어셈블리의 메타데이터를 보충합니다. 서명 도구(PatchSigner)의 같은 이름 상수와 같은 값입니다.
        /// </summary>
        public const string AotMetadataPrefix = "aotmeta.";

        /// <summary>
        /// 에디터 시험 패치 DLL 경로를 적는 SessionState 키. 에디터 메뉴(패치 빌더)가 쓰고 런타임의 에디터 시험 경로가 읽습니다.
        /// </summary>
        public const string EditorPatchSessionKey = "CocoaLib.Hotfix.EditorPatchPath";

        /// <summary>code 항목 id 의 종류. aotmeta 접두사를 먼저 보고, 그다음 .dll/.pdb 확장자(대소문자 무시)를 봅니다.</summary>
        public static HotfixEntryKind ClassifyEntryId(string id)
        {
            if (id == null)
            {
                return HotfixEntryKind.Invalid;
            }

            if (id.Length > AotMetadataPrefix.Length && id.StartsWith(AotMetadataPrefix, StringComparison.Ordinal))
            {
                return HotfixEntryKind.AotMetadata;
            }

            if (id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return HotfixEntryKind.Dll;
            }

            return id.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ? HotfixEntryKind.Pdb : HotfixEntryKind.Invalid;
        }

        /// <summary>PE 형식(머리 "MZ")으로 보이는지. 패치 DLL 과 AOT 메타데이터가 받아들일 최소 형식입니다.</summary>
        public static bool LooksLikePe(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 2 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z';
        }
    }
}
