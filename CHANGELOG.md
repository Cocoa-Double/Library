# Changelog

## [0.3.0] - 2026-12-01

### Breaking
- `ResourceManager` 를 `AssetGroupManager` 로 이름 변경 (`UnityEngine.ResourceManagement.ResourceManager` 와의 모호한 참조 회피). 호출부의 클래스 이름만 바꾸면 된다.
- UniTask(`com.cysharp.unitask` 2.3.0 이상)가 설치되면 `COCOALIB_UNITASK` 가 자동으로 정의되어 `Factory.Preload`, `AsyncSingleton.InitializeAsync` 의 반환 타입이 `UniTask` 가 된다. `Task` 로 override 한 코드는 반환 타입을 바꿔야 한다. 기존 `UNITASK_SUPPORTED` 심볼은 더 이상 쓰지 않는다.
- `Factory.ResetToDefault` 이후 나가 있던 인스턴스는 Return 할 때 새 풀로 돌아가지 않고 파괴된다.

### Added
- `Factory.RemoveData(id)`, `Factory.RemoveData(T data)`: ID 단위 등록 제거. 풀에 남은 인스턴스는 파괴하고, 나가 있던 인스턴스는 Return 할 때 파괴한다.

### Changed
- `FactoryLoader`: 해제(`ReleaseKey`, `ReleaseLabel`, `ReleaseAll`)할 때 자신이 등록한 데이터를 Factory 에서 먼저 지운 뒤 에셋을 해제한다.
- `FactoryLoader.LoadAndPreloadAsync`: Preload 도중 해제되면 false 를 돌려준다.

### Fixed
- `UNITASK_SUPPORTED` 를 정의하면 코어 어셈블리에 UniTask 참조가 없어 컴파일 에러가 나던 문제.
- `Factory.ResetToDefault` 가 풀과 파괴 대기 큐의 인스턴스를 파괴하지 않고 버려 씬에 남던 문제.
- 에디터 모드에서 Factory 가 인스턴스를 파괴할 때 `Destroy` 에러가 나던 문제 (`DestroyImmediate` 사용).

## [0.2.0] - 2026-12-01
- Addressables 선택 모듈 `CocoaLib.Addressables` 추가 (UniTask, Addressables 설치 시에만 컴파일).
- `AssetLoader`: 참조 카운트로 핸들을 공유하는 에셋 로더, `AssetCacheKey` 캐시 키와 상태 스냅샷.
- `ResourceHandler`: 콜백으로 결과를 받는 로드 API.
- `ResourceManager`: 그룹 단위로 해제하는 리소스 관리자 (Prefab, Sprite, 기타 에셋).
- `FactoryLoader`, `AddressableSoundLoader`: Factory 프리팹, 사운드 등록 브리지.

## [0.1.1] - 2026-11-29
- SoundLibraryWindow: `Event` 가 `Cocoa.Lib.Event` 네임스페이스로 해석되던 컴파일 에러 수정 (`UnityEngine.Event` 명시).

## [0.1.0] - 2026-11-29
- UPM 패키지(git URL 설치) 구성 추가.
