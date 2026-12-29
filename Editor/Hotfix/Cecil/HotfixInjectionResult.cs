using System.Collections.Generic;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>어셈블리 하나의 주입 결과입니다.</summary>
    public sealed class HotfixInjectionResult
    {
        public string AssemblyName;

        /// <summary>주입하지 않았으면 true(대상 없음, 금지 어셈블리).</summary>
        public bool Skipped;

        public string SkipReason;

        /// <summary>
        /// 이미 주입된 어셈블리를 다시 만났고(Bee 증분 빌드), 안에 넣어 둔 기록과 지금 내용·지문이 같아 그대로 썼으면 true. Map 은 넣어 둔 기록입니다.
        /// </summary>
        public bool Reused;

        /// <summary>hotfix-map 에 들어갈 기록(Skipped 면 후보 제외 목록만).</summary>
        public HotfixMapAssembly Map = new HotfixMapAssembly();

        /// <summary>더한 IL 바이트(분기 + 생성 타입 메서드 본문, 명령어 크기 합).</summary>
        public int AddedIlBytes;

        /// <summary>주입 후 본문 해시(빌드 ID 재료). BuildId 상수와 GetBuildId() 는 빼고 계산합니다.</summary>
        public string ContentHash;

        public HotfixInjectionStats Stats = new HotfixInjectionStats();

        /// <summary>경고(예: [Hotfixable] 을 직접 붙였는데 주입하지 못한 메서드). 빌드 훅이 콘솔에 남기고 보고서에 적습니다.</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>HybridCLR 표시 타입을 넣었는지(HotfixInjectionOptions.HybridClr). link.xml 이 그 타입을 보존합니다.</summary>
        public bool HybridClr;
    }
}
