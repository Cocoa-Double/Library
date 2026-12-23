namespace Cocoa.Lib.Hotfix
{
    /// <summary>부팅 때 코드 핫픽스 적용 결과입니다.</summary>
    public enum HotfixBootStatus
    {
        /// <summary>아직 부팅 단계가 돌지 않았습니다.</summary>
        NotStarted = 0,

        /// <summary>주입된 어셈블리가 없습니다(핫픽스를 쓰지 않는 빌드).</summary>
        NotInjected,

        /// <summary>자동 적용이 꺼졌거나 킬 스위치로 꺼져 있습니다.</summary>
        Disabled,

        /// <summary>이 런타임에 실행기가 없습니다(HybridCLR 가 없는 IL2CPP).</summary>
        Unsupported,

        /// <summary>캐시에 이 빌드용 패치가 없습니다.</summary>
        NoPatch,

        /// <summary>저장된 매니페스트 서명이나 DLL 해시가 맞지 않아 올리지 않았습니다.</summary>
        VerifyFailed,

        /// <summary>반복된 비정상 종료로 이 패치를 끄고 원본 코드로 돌아갔습니다(코드 슬롯을 비움).</summary>
        RolledBack,

        /// <summary>패치가 다른 빌드용이라(Apply 가 -1) 아무것도 대입하지 않았습니다.</summary>
        BuildMismatch,

        /// <summary>올리거나 Apply 하다 예외가 났거나, AOT 메타데이터 보충(IL2CPP + HybridCLR)에 실패해 패치를 올리지 않았습니다.</summary>
        LoadFailed,

        /// <summary>적용했습니다.</summary>
        Applied,

        /// <summary>에디터 시험 경로로 서명 없이 적용했습니다(에디터 전용).</summary>
        AppliedUnsignedInEditor
    }
}
