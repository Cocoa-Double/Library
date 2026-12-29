using System.Runtime.CompilerServices;

//== 테스트가 공용 도우미의 내부 훅(SafeEvent.ErrorSink 등)으로 네이티브 로그 없이 동작을 확인하도록 내부 기능을 엽니다.
[assembly: InternalsVisibleTo("CocoaLib.Editor.Tests")]
