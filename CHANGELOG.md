# Changelog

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
