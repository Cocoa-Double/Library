namespace Cocoa.Lib.Hotfix
{
    /// <summary>code 항목 id 의 종류입니다(<see cref="HotfixNames.ClassifyEntryId"/>).</summary>
    public enum HotfixEntryKind
    {
        /// <summary>.dll, .pdb, aotmeta.{어셈블리} 가 아님.</summary>
        Invalid,

        /// <summary>패치 DLL(.dll).</summary>
        Dll,

        /// <summary>패치 DLL 의 디버그 기호(.pdb).</summary>
        Pdb,

        /// <summary>AOT 메타데이터 보충(<see cref="HotfixNames.AotMetadataPrefix"/> + 어셈블리 이름).</summary>
        AotMetadata
    }
}
