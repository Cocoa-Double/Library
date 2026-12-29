using System.Runtime.CompilerServices;

//== 테스트가 공개 API 를 늘리지 않고 브리지 장부(AssetBridgeLedger) 같은 내부 순수 로직을 확인하도록 허용합니다.
[assembly: InternalsVisibleTo("CocoaLib.Addressables.Editor.Tests")]
