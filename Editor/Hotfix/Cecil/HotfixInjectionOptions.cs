using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>주입 범위 모드입니다.</summary>
    public enum HotfixInjectionMode
    {
        /// <summary>[Hotfixable] 이 붙은 함수(와 붙은 타입·프로퍼티의 함수)만. 기본.</summary>
        Explicit = 0,

        /// <summary>[assembly: Hotfixable] 어셈블리의 모든 함수에서 [NoHotfix] 와 자동 제외를 뺀 것(설정 AutoInjectAll).</summary>
        AssemblyWide
    }

    /// <summary>
    /// 주입기에 넘기는 규칙 묶음입니다. 프로젝트 설정(HotfixSettings)에서 만들며, UnityEditor 에 기대지 않아 테스트가 직접 만듭니다.
    /// </summary>
    /// <remarks>
    /// <para><b>하드 거부</b>(속성으로도 켤 수 없음): <see cref="HardDeniedAssemblies"/>, <see cref="HardDeniedNamespaces"/>, <see cref="DeniedNamePatterns"/>.
    /// CocoaLib 의 Security(네임스페이스)·Ads(어셈블리), 핫픽스·패치 기반 코드 자체(킬 스위치가 패치로 바뀌면 안 됨), 그리고 결제·인증으로 보이는 이름입니다.</para>
    /// <para><b>기본 제외</b>(설정으로 켤 수 있음): <see cref="DefaultExcludedAssemblies"/>, <see cref="DefaultExcludedNamespaces"/> — Save, Network. <see cref="OptIn"/> 에 이름을 적으면 켭니다.</para>
    /// <para>이름 패턴은 대소문자를 무시한 부분 문자열이며 타입 전체 이름과 메서드 이름에 맞춥니다. 끝의 '*' 는 앞부분 일치입니다(어셈블리 이름).</para>
    /// </remarks>
    public sealed class HotfixInjectionOptions
    {
        public HotfixInjectionMode Mode = HotfixInjectionMode.Explicit;

        /// <summary>[assembly: Hotfixable] 없이도 어셈블리 전체를 대상으로 볼 어셈블리 이름(서드파티, CocoaLib 의 기본 제외 모듈을 켤 때).</summary>
        public List<string> ExtraAssemblies = new List<string>();

        public List<string> HardDeniedAssemblies = new List<string> { "CocoaLib.Ads*", "CocoaLib.Patch*", "CocoaLib.Hotfix*", "CocoaLib.Editor*", "UnityEngine*", "UnityEditor*", "Unity.*", "System*", "mscorlib", "netstandard", "Mono.*" };

        public List<string> HardDeniedNamespaces = new List<string> { "Cocoa.Lib.Security", "Cocoa.Lib.Ads", "Cocoa.Lib.Patch", "Cocoa.Lib.Hotfix" };

        public List<string> DeniedNamePatterns = new List<string> { "Purchase", "Payment", "Billing", "Receipt", "Authenticat", "Authoriz", "Login", "SignIn", "Credential", "Password" };

        public List<string> DefaultExcludedAssemblies = new List<string> { "CocoaLib.Network*" };

        public List<string> DefaultExcludedNamespaces = new List<string> { "Cocoa.Lib.Save", "Cocoa.Lib.Network" };

        /// <summary>기본 제외 중 켤 이름(어셈블리 이름 또는 네임스페이스).</summary>
        public List<string> OptIn = new List<string>();

        /// <summary>원본 본문 복사본(Foo__orig)을 만들지(기본 false). 패치에서 원래 동작을 부를 때 씁니다.</summary>
        public bool GenerateOriginalCopy;

        /// <summary>
        /// private 멤버 접근 통로 범위(기본 Auto). 통로는 빌드 크기를 늘리고(IL2CPP 는 C++ 로 몇 배), 출시 뒤 private 상태를 바꾸는 길이 되므로 필요한 만큼만 엽니다.
        /// [NoHotfix]·금지 이름·하드 거부 네임스페이스의 멤버는 범위와 상관없이 열지 않습니다.
        /// </summary>
        public HotfixAccessorScope AccessorScope = HotfixAccessorScope.Auto;

        /// <summary>
        /// 자동 주입(AssemblyWide)에서 이 IL 바이트 수 이하의 단순 메서드는 빼고 이유를 남깁니다(기본 16, 0 이면 빼지 않음). [Hotfixable] 을 직접 붙인 메서드는 크기와 상관없이 주입합니다.
        /// 자동 프로퍼티 접근자(백킹 필드만 읽고 씀)도 자동 주입에서 뺍니다.
        /// </summary>
        public int MinMethodIlBytes = 16;

        /// <summary>
        /// HybridCLR 를 켠 IL2CPP 빌드용 주입인지(기본 false, 빌드 훅이 정함). 켜면 ① 주입한 어셈블리에 표시 타입(__HotfixHybridClr)을 넣어 런타임 HybridCLR 실행기가
        /// 그 빌드에서만 동작하게 하고 ② public 이 아닌(internal·protected internal 등) 비제네릭 메서드·생성자·프로퍼티 접근자에도 private 과 같은 범위 규칙으로 통로를 만듭니다.
        /// HybridCLR 는 인터프리터 → AOT 호출용 브리지(M2N)를 public 이 아닌 비제네릭 메서드에는 만들지 않아, 패치가 그런 메서드를 직접 부르면 실행 중 예외가 나기 때문입니다.
        /// 제네릭 메서드와 제네릭 타입의 메서드는 접근 수준과 상관없이 브리지 대상이라 직접 부릅니다.
        /// 필드 접근은 브리지가 필요 없어 그대로입니다. Mono 빌드는 끈 채로 둡니다(빌드 ID·통로가 바뀌지 않음).
        /// </summary>
        public bool HybridClr;

        #region Matching

        public static bool MatchesName(string name, IList<string> patterns)
        {
            if (string.IsNullOrEmpty(name) || patterns == null)
            {
                return false;
            }

            for (int i = 0; i < patterns.Count; i++)
            {
                string pattern = patterns[i];
                if (string.IsNullOrEmpty(pattern))
                {
                    continue;
                }

                if (pattern.EndsWith("*", StringComparison.Ordinal))
                {
                    if (name.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                else if (string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool MatchesNamespace(string ns, IList<string> namespaces)
        {
            if (string.IsNullOrEmpty(ns) || namespaces == null)
            {
                return false;
            }

            for (int i = 0; i < namespaces.Count; i++)
            {
                string candidate = namespaces[i];
                if (string.IsNullOrEmpty(candidate))
                {
                    continue;
                }

                if (string.Equals(ns, candidate, StringComparison.Ordinal) || ns.StartsWith(candidate + ".", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool ContainsPattern(string text, IList<string> patterns, out string matched)
        {
            matched = null;
            if (string.IsNullOrEmpty(text) || patterns == null)
            {
                return false;
            }

            for (int i = 0; i < patterns.Count; i++)
            {
                if (!string.IsNullOrEmpty(patterns[i]) && text.IndexOf(patterns[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matched = patterns[i];
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}
