using System.Runtime.CompilerServices;

//== 테스트가 공개 API 를 늘리지 않고 주입기·패치 빌더의 내부 도우미를 쓰도록 허용합니다.
[assembly: InternalsVisibleTo("CocoaLib.Hotfix.Editor.Tests")]
