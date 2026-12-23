using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 한 빌드의 주입 결과(hotfix-map.json)입니다. 패치 빌더와 Suggest Patch Targets 가 기준 빌드로 씁니다.
    /// </summary>
    /// <remarks>
    /// 슬롯 id ↔ 원본 메서드 전체 시그니처 ↔ 원래 IL 해시를 적습니다. 빌드 ID 폴더(HotfixBuilds/{buildId}/)에 주입된 어셈블리 사본과 함께 보관해,
    /// 몇 달 뒤에도 그 빌드에 맞는 패치를 만들 수 있게 합니다. JsonUtility 로 읽고 씁니다.
    /// </remarks>
    [Serializable]
    public sealed class HotfixMap
    {
        public const string FileName = "hotfix-map.json";

        /// <summary>코드 빌드 ID: 어셈블리 ID 들을 정렬해 '+' 로 이은 값(런타임 PatchBuildInfo.CodeBuildId, 매니페스트 code 항목의 buildId 와 같음).</summary>
        public string buildId;

        /// <summary>플레이어 지문(Unity 버전·백엔드·플랫폼·development 여부·모든 스크립트 DLL 의 MVID).</summary>
        public string fingerprint;

        /// <summary>지문을 만든 빌드 조건 문자열(사람이 읽는 용도).</summary>
        public string environment;

        /// <summary>기준 빌드의 API 호환 수준(ApiCompatibilityLevel 이름). 패치 컴파일의 시스템 참조를 같은 수준으로 고릅니다.</summary>
        public string apiCompatibility;

        /// <summary>development 빌드였는지. 패치 빌더·Suggest 가 같은 조건(DEBUG 정의 등)으로 컴파일하는 데 씁니다.</summary>
        public bool development;

        /// <summary>IL2CPP + HybridCLR 빌드였는지. 그런 빌드는 잘라낸 AOT DLL 을 aot-metadata.json 으로 함께 보관하고, 패치 빌더가 보충 메타데이터를 고릅니다.</summary>
        public bool hybridClr;

        /// <summary>만든 시각(UTC).</summary>
        public string createdAt;

        /// <summary>만든 Unity 버전·플랫폼 같은 참고 정보.</summary>
        public string note;

        public List<HotfixMapAssembly> assemblies = new List<HotfixMapAssembly>();

        public HotfixMapAssembly FindAssembly(string name)
        {
            for (int i = 0; i < assemblies.Count; i++)
            {
                if (assemblies[i].name == name)
                {
                    return assemblies[i];
                }
            }

            return null;
        }
    }

    /// <summary>대상 어셈블리 하나의 기록입니다.</summary>
    [Serializable]
    public sealed class HotfixMapAssembly
    {
        public string name;

        /// <summary>이 어셈블리의 __HotfixSlots.BuildId 값(이름·내용 해시·지문의 해시).</summary>
        public string buildId;

        /// <summary>주입 후 내용 해시(BuildId 상수와 GetBuildId() 제외).</summary>
        public string contentHash;

        /// <summary>주입 당시 플레이어 지문.</summary>
        public string fingerprint;

        public List<HotfixMapSlot> slots = new List<HotfixMapSlot>();
        public List<HotfixMapAccessor> accessors = new List<HotfixMapAccessor>();
        public List<HotfixMapExclusion> excluded = new List<HotfixMapExclusion>();
    }

    /// <summary>주입한 메서드 하나와 그 슬롯입니다.</summary>
    [Serializable]
    public sealed class HotfixMapSlot
    {
        /// <summary>슬롯 필드 이름(S_번호).</summary>
        public string field;

        /// <summary>원본 메서드의 Cecil 전체 이름.</summary>
        public string method;

        /// <summary>선언 타입 전체 이름(중첩은 '/').</summary>
        public string declaringType;

        /// <summary>메서드 이름.</summary>
        public string name;

        /// <summary>정적/인스턴스 포함 시그니처 문자열.</summary>
        public string signature;

        /// <summary>시그니처 해시.</summary>
        public string signatureHash;

        /// <summary>주입 전 원래 본문 IL 해시.</summary>
        public string ilHash;

        /// <summary>슬롯 델리게이트 타입 전체 이름.</summary>
        public string delegateType;

        /// <summary>인스턴스 메서드면 true(패치 첫 인자가 self).</summary>
        public bool hasThis;

        /// <summary>원본 본문 복사본(Foo__orig) 이름. 없으면 빈 문자열.</summary>
        public string originalCopy;
    }

    /// <summary>private 멤버 하나의 접근 통로입니다.</summary>
    [Serializable]
    public sealed class HotfixMapAccessor
    {
        /// <summary>field, method, ctor.</summary>
        public string kind;

        /// <summary>원래 멤버의 Cecil 전체 이름.</summary>
        public string member;

        /// <summary>통로 클래스의 전체 이름(예: Game.Player/__HotfixAccess).</summary>
        public string host;

        /// <summary>통로 클래스 안의 메서드 이름.</summary>
        public string accessor;
    }

    /// <summary>후보였지만 뺀 메서드와 이유입니다(Injection Report).</summary>
    [Serializable]
    public sealed class HotfixMapExclusion
    {
        public string method;
        public string reason;
    }
}
