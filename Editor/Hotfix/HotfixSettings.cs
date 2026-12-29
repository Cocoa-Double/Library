using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>private 멤버 접근 통로(T/__HotfixAccess)를 어디까지 만들지입니다.</summary>
    public enum HotfixAccessorScope
    {
        /// <summary>필드 통로는 주입한 타입마다, 메서드·생성자 통로는 [Hotfixable] 이 타입(또는 바깥 타입)에 붙은 경우만. 기본.</summary>
        Auto = 0,

        /// <summary>만들지 않음.</summary>
        None,

        /// <summary>필드 통로만.</summary>
        Fields,

        /// <summary>필드와 메서드·생성자 통로 모두.</summary>
        FieldsAndMethods
    }

    /// <summary>주입한 어셈블리를 UnityLinker 에서 얼마나 보존할지(link.xml)입니다.</summary>
    public enum HotfixPreserveMode
    {
        /// <summary>생성물(슬롯·표식·통로 클래스)만. 기본. 게임 코드가 부르지 않는 public 멤버는 링커가 지울 수 있어, 패치가 그런 멤버를 부르면 기준 빌드에서 실패합니다.</summary>
        GeneratedOnly = 0,

        /// <summary>주입한 메서드가 있는 타입(과 통로를 연 타입) 전체.</summary>
        OwnerTypes,

        /// <summary>주입한 어셈블리 전체. 빌드 크기가 가장 큽니다.</summary>
        All
    }

    /// <summary>
    /// 핫픽스 프로젝트 설정입니다. ProjectSettings/CocoaLibHotfixSettings.asset 에 저장돼 저장소에 함께 올라갑니다(개인키는 여기에 두지 않음).
    /// </summary>
    /// <remarks>
    /// 화면은 Project Settings > Cocoa Lib > Hotfix(HotfixSettingsProvider)입니다. 값은 주입기(빌드 훅), 패치 빌더, 에디터 주입이 읽습니다.
    /// 목록 값의 의미는 HotfixInjectionOptions(주입 규칙)와 HotfixPatchRewriteOptions(패치 검사)를 보세요. 이 클래스는 Mono.Cecil 없이도 컴파일됩니다.
    /// </remarks>
    [FilePath("ProjectSettings/CocoaLibHotfixSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class HotfixSettings : ScriptableSingleton<HotfixSettings>
    {
        #region Constants

        /// <summary>핫픽스 에디터 메뉴의 루트. MenuItem 은 컴파일 시간 상수가 필요해 메뉴 경로를 MenuRoot + "이름" 으로 씁니다.</summary>
        public const string MenuRoot = "Cocoa/Lib/Hotfix/";

        /// <summary>핫픽스 에디터 도구가 만드는 파일의 폴더(프로젝트 루트 기준). 기준 빌드 사본, 원본 DLL, link.xml, 에디터 시험 패치가 이 아래에 있습니다.</summary>
        public const string LibraryFolder = "Library/CocoaHotfix";

        #endregion

        #region Fields

        [Tooltip("빌드 때 IL 주입을 합니다. 끄면 [Hotfixable] 이 있어도 주입하지 않습니다")]
        public bool Enabled;

        [Tooltip("[assembly: Hotfixable] 어셈블리의 모든 함수에 자동 주입합니다(경고 확인 후에만 켜짐)")]
        public bool AutoInjectAll;

        [Tooltip("에디터 컴파일 결과(Library/ScriptAssemblies)에도 주입해 Play 모드에서 패치를 시험합니다. 실험적 기능입니다")]
        public bool InjectInEditor;

        [Tooltip("IL2CPP 이고 HybridCLR 가 없거나 꺼져 있어도 주입합니다. 패치는 실행되지 않으며 빌드 크기·시간 측정용입니다")]
        public bool InjectIl2cppWithoutInterpreter;

        [Tooltip("원본 본문 복사본(Foo__orig)을 만들어 패치에서 원래 동작을 부를 수 있게 합니다")]
        public bool GenerateOriginalCopy;

        [Tooltip("private 멤버 접근 통로 범위. Auto: 필드는 주입한 타입마다, 메서드는 [Hotfixable] 을 붙인 타입만")]
        public HotfixAccessorScope AccessorScope = HotfixAccessorScope.Auto;

        [Tooltip("UnityLinker 보존 범위(link.xml). 기본은 생성물만")]
        public HotfixPreserveMode PreserveMode = HotfixPreserveMode.GeneratedOnly;

        [Tooltip("자동 주입에서 뺄 단순 메서드의 IL 바이트 상한(0 이면 빼지 않음). [Hotfixable] 을 직접 붙인 메서드는 그대로 주입합니다")]
        public int MinMethodIlBytes = 16;

        [Tooltip("기준 빌드 보관에 PDB 도 넣습니다(패치 디버깅용, 보관 크기 증가)")]
        public bool ArchivePdb = true;

        [Tooltip("[assembly: Hotfixable] 없이도 전체 주입 대상으로 볼 어셈블리 이름(끝 '*' 는 앞부분 일치)")]
        public List<string> ExtraAssemblies = new List<string>();

        [Tooltip("기본 제외(Save·Network) 중 켤 어셈블리·네임스페이스 이름")]
        public List<string> OptIn = new List<string>();

        [Tooltip("주입하지 않을 결제·인증 이름(타입 전체 이름·메서드 이름 부분 일치). [Hotfixable] 로도 켤 수 없습니다")]
        public List<string> DeniedNamePatterns = new List<string> { "Purchase", "Payment", "Billing", "Receipt", "Authenticat", "Authoriz", "Login", "SignIn", "Credential", "Password" };

        [Tooltip("패치에서 부를 수 없는 멤버 접두사(기본 목록에 더함). 예: 결제·인증 SDK 네임스페이스")]
        public List<string> ExtraForbiddenPrefixes = new List<string>();

        [Tooltip("패치 DLL 하나에 담을 수 있는 패치 메서드 수(0 이면 제한 없음)")]
        public int MaxPatchMethods = 50;

        [Tooltip("패치 소스 폴더(프로젝트 루트 기준). Assets 밖이라 게임 코드로 컴파일되지 않습니다")]
        public string PatchSourceFolder = "HotfixPatches";

        [Tooltip("빌드 ID 별 기준 빌드 보관 폴더(프로젝트 루트 기준). 버전 관리에 넣어 두면 몇 달 뒤에도 그 빌드용 패치를 만들 수 있습니다")]
        public string BuildsFolder = "HotfixBuilds";

        [Tooltip("에디터 메뉴가 서명에 쓰는 개발용 키 ID(dev- 로 시작). 비우면 키 폴더의 첫 dev- 키")]
        public string DevKeyId = string.Empty;

        [Tooltip("빌드 전 개인키 검사(PatchKeyGuard)에서 건너뛸 경로(프로젝트 루트 기준 폴더 또는 파일). 서드파티 SDK 의 테스트 인증서처럼 일부러 둔 파일용")]
        public List<string> KeyGuardExcludedPaths = new List<string>();

        [Tooltip("IL2CPP + HybridCLR 출시 빌드에서 슬롯 시그니처가 마지막 'HybridCLR 빌드 준비(Generate All)' 이후 바뀌었으면 빌드를 멈춥니다. 끄면 경고만 남깁니다")]
        public bool HybridClrBridgeCheck = true;

        [Tooltip("패치에 넣는 AOT 메타데이터에서 제네릭이 아닌 메서드 본문을 지워 크기를 줄입니다(HybridCLR AOTAssemblyMetadataStripper)")]
        public bool StripAotMetadata = true;

        [Tooltip("패치에 넣는 AOT 메타데이터 항목 하나의 크기 상한(바이트). 런타임 HotfixPatchHandler.MaxAotMetadataBytes(기본 16MB)와 맞추세요")]
        public int MaxAotMetadataBytes = 16 * 1024 * 1024;

        #endregion

        #region Public API

        /// <summary>바뀐 값을 ProjectSettings 에 씁니다.</summary>
        public void SaveSettings()
        {
            Save(true);
        }

        /// <summary>프로젝트 루트 기준 경로를 절대 경로로.</summary>
        public static string ProjectPath(string relative)
        {
            string root = System.IO.Path.GetDirectoryName(Application.dataPath);
            return string.IsNullOrEmpty(relative) ? root : System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
        }

        /// <summary><see cref="LibraryFolder"/> 아래 경로를 절대 경로로.</summary>
        public static string LibraryPath(string relative)
        {
            return ProjectPath(System.IO.Path.Combine(LibraryFolder, relative));
        }

        #endregion
    }
}
