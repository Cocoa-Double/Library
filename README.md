# CocoaLib

Unity 공용 라이브러리 (Unity 6000.0+).

## 설치 (Package Manager → git URL)

`Window > Package Manager > + > Install package from git URL...` 에 입력:

```
https://github.com/Cocoa-Double/Library.git
```

특정 버전 고정 (태그):

```
https://github.com/Cocoa-Double/Library.git#v0.4.0
```

또는 `Packages/manifest.json` 에 직접 추가:

```json
"com.cocoa.lib": "https://github.com/Cocoa-Double/Library.git#v0.4.0"
```

## 선택 모듈

아래 어셈블리는 해당 패키지가 설치돼 있을 때만 컴파일됩니다 (asmdef versionDefines).

| 어셈블리 | 필요 패키지 |
|---|---|
| `CocoaLib.Addressables` | `com.cysharp.unitask`, `com.unity.addressables` |
| `CocoaLib.Network` | `com.cysharp.unitask` |
| `CocoaLib.Save.Newtonsoft` | `com.unity.nuget.newtonsoft-json` |
| `CocoaLib.Tweening.PrimeTween` | `com.kyrylokuzyk.primetween` |
| `CocoaLib.Tweening.DOTween` | `com.demigiant.dotween` (UPM 설치 시) |

## 업데이트 배포

1. `package.json` 의 `version` 올리기, `CHANGELOG.md` 기록
2. 커밋 후 `git tag vX.Y.Z && git push origin main --tags`
