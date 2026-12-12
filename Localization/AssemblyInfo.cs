using System.Runtime.CompilerServices;

//== UI 컴포넌트가 공개 API 를 늘리지 않고 Localizer 의 내부 등록 API(ILocalizedTarget)와 컴포넌트 전용 조회를 쓰도록 허용합니다.
[assembly: InternalsVisibleTo("CocoaLib.Localization.UI")]
