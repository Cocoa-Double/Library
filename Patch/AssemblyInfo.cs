using System.Runtime.CompilerServices;

//== 핫픽스 런타임이 부팅 때 빌드 ID(PatchBuildInfo.CodeBuildId)를 채우고, 테스트가 캐시 루트·킬 스위치·원격 설정을 초기화하도록 내부 기능을 엽니다.
[assembly: InternalsVisibleTo("CocoaLib.Hotfix")]
[assembly: InternalsVisibleTo("CocoaLib.Editor.Tests")]
[assembly: InternalsVisibleTo("CocoaLib.Hotfix.Editor.Tests")]
