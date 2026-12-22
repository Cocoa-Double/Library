# Patch 샘플 — 원격 설정과 킬 스위치

서명된 매니페스트로 원격 설정을 바꾸고, 원격에서 기능을 끄는 흐름을 서버 없이 로컬 폴더로 보여 줍니다.

1. 빈 씬의 오브젝트에 `PatchSampleView` 를 붙입니다.
2. 메뉴 `Cocoa > Lib > Samples > Patch > 로컬 서버 폴더에 게시 (dev 키)` — `ServerData/publish.json` 을 개발용 키 `dev-sample` 로 서명해 프로젝트 루트의 `PatchServer/live/` 에 씁니다. 키가 없으면 `~/.cocoalib/keys` 에 만들고 공개키를 이 샘플의 `Resources` 에 둡니다. 명세의 `appId` 가 비어 있으면 이 프로젝트의 `Application.identifier` 를 넣고(매니페스트의 appId 가 앱과 같아야 받음), 처음 게시하는 폴더면 sequence 1 로 시작합니다.
3. Play → `확인·적용`. `welcome_text`, `gold_rate`(config 파일), `event_name`(매니페스트 인라인 config)이 바뀝니다.
4. `ServerData/config/main.json` 의 값을 고치고 2 번 메뉴로 다시 게시 → `확인·적용`. sequence 는 자동으로 1 씩 오릅니다.
5. `publish.json` 의 `killSwitch.disabledFeatures` 에 `"event"` 를 넣고 게시 → 이벤트 버튼이 꺼집니다. 다시 빼고 게시하면 돌아옵니다.
6. `PatchServer` 폴더를 지우고 Play 해도 마지막으로 검증된 값이 남습니다(오프라인 동작).

- 개발용 키(dev-)로 서명했으므로 에디터와 Development Build 에서만 받아들입니다. 출시 빌드는 출시용 키(PatchSignerCli)로 서명한 매니페스트만 받습니다.
- http 서버로 시험하려면 `PatchServer` 폴더에서 정적 서버를 띄우고(예: `python -m http.server 8000`) `Base Url` 에 `http://localhost:8000/live/` 를 넣습니다. 빌드에서 http 로 받으려면 Player Settings > Other Settings > `Allow downloads over HTTP` 를 바꿔야 합니다(Unity 2022 이후 기본값 `Not allowed` 에서는 요청이 시작되지 않고 `DownloadFailed` 로 끝남).
