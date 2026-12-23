using System.Runtime.CompilerServices;

//== 테스트가 공개 API 를 늘리지 않고 부팅 적용 본체(ApplyFromCache), 부팅 가드, 레지스트리 내부를 쓰도록 허용합니다.
[assembly: InternalsVisibleTo("CocoaLib.Editor.Tests")]
[assembly: InternalsVisibleTo("CocoaLib.Hotfix.Editor.Tests")]

//== IL2CPP 실행기(선택 어셈블리)가 부팅 때 자신을 기본 실행기로 등록합니다(HotfixRuntime.RegisterPlatformLoader).
[assembly: InternalsVisibleTo("CocoaLib.Hotfix.HybridCLR")]
