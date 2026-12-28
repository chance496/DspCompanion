# DSP Companion

Dyson Sphere Program 싱글플레이에 **같이 공장을 짓는 동료 한 명**을 더하는 모드입니다. 동료는 자기 가방과 에너지로 움직이며 광석을 캐고, 공장을 짓고, 연구합니다. 옆에서 같이 지어도 되고 다른 일을 해도 됩니다.

**1.2.9를 쓰고 있다면 1.3.0으로 업데이트하세요.** 첫 화물 정거장 부품을 만들 때 저장했다가 불러오면 동료가 몇 시간씩 새 기계를 짓지 못하던 문제를 고쳤습니다. 먼저 세이브 폴더를 통째로 백업하세요.

> 화면과 대사는 한국어만 지원합니다. For other readers: [English summary](#english-summary)

![공장에서 일하는 동료와 동료 창](docs/images/companion.png)

- [설치](#설치)
- [빠른 시작](#빠른-시작)
- [사용 설명서](docs/guide.ko.md)
- [시험 결과](docs/test-results.ko.md)
- [변경 내역](CHANGELOG.md)

## 무엇을 하나

**스피어 완공**을 맡기면 연구와 생산부터 다이슨 스피어 한 겹을 짓는 일까지 진행합니다. 완공 시간은 시뮬레이터에서 쟀습니다. 시뮬레이터는 화면 없이 게임의 공장 코드를 돌리는 시험용 프로그램입니다.

- 동료를 부르거나 따라오게 할 수 있습니다. 따라오면서도 전력을 보충하고 플레이어의 건설 예정을 함께 짓습니다.
- **공장 점검해 줘**를 누르면 **점검 결과**에서 멈춘 설비의 위치와 원인을 볼 수 있습니다.
- 물 위로 컨베이어 벨트를 잇고, 광석이 바닥난 자기 채굴기와 딸린 설비를 치웁니다. 매트릭스 생산 라인에 연결된 채굴기는 남깁니다.
- 같은 항성계의 다른 행성에 광산과 화물 정거장, 궤도 수집기를 짓습니다. 플레이어가 부르면 다른 행성에 갔다가 돌아올 수도 있습니다.
- 대화 상황 704가지에 동료 대사 5,979줄과 플레이어가 고를 수 있는 답 1,190개가 있습니다. **말수**를 줄이거나 끌 수 있습니다.

## 게임 규칙

1.2.9에서는 동료가 일부 작업에 필요한 시간과 에너지를 덜 썼습니다. 1.3.0에서 [확인한 차이](CHANGELOG.md#게임-규칙)를 고쳤습니다.

- 새 게임을 시작한 플레이어와 똑같은 시작 물품으로 합류합니다.
- 건물에 쓸 자재를 내고 건설 드론을 보냅니다. 드론의 출발 준비와 동료의 대기권 통과에 걸리는 시간도 셉니다. 빨리 걷거나 물 위에 떠 있으면 에너지를 더 씁니다.
- 기계에 손으로 넣을 수 있는 양과 손이 닿는 거리에 제한이 있습니다.
- 플레이어가 지은 건물은 철거하지 않습니다. 플레이어가 기계를 바꾸고 제작할 물건을 비워 두면 그대로 둡니다.

플레이어와 다른 점도 있습니다.

- 기본 설정에서는 걸을 때 건물과 물에 막히지 않고 지나갑니다. 설정 파일의 `IgnoreBodyCollisions`를 `false`로 바꾸면 이 기능이 꺼집니다.
- 플레이어가 없는 행성에서는 모드가 이동 경로, 지형, 건물 간격과 드론 경로를 자체적으로 확인하고 시간과 에너지를 어림잡습니다.
- 동료는 무선 동력 타워에서 충전하지 않고 자기 반응기만 씁니다.
- 다크 포그가 동료를 공격하지 않습니다.

## 필요한 것

| 항목 | 시험한 버전 |
|---|---|
| Dyson Sphere Program (Windows) | 0.10.35.29659 |
| [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (Windows x64) | 5.4.23.6 |

다른 게임 버전, 다른 모드, 멀티플레이 모드(Nebula)와 함께 쓰는 것은 시험하지 않았습니다.

## 설치

1. **게임을 끄고 세이브 폴더를 통째로 백업합니다.** 보통 `문서\Dyson Sphere Program\Save`이고, 동료의 기록도 그 안의 `DspCompanion` 폴더에 있습니다.
2. BepInEx 5(Windows x64)를 게임 폴더에 풀고, 게임을 한 번 켰다가 끕니다.
3. [Releases](https://github.com/chance496/DspCompanion/releases)에서 `DSPCompanion-1.3.0.zip`을 받아 안에 든 `BepInEx` 폴더를 게임 폴더에 합칩니다.
4. 아래 위치에 파일이 있으면 끝입니다.

```text
게임 폴더\BepInEx\plugins\DspCompanion\DspCompanion.dll
```

**업데이트**할 때는 게임을 끄고 세이브 폴더를 통째로 백업한 뒤 같은 위치에 덮어씁니다. **제거**할 때는 `BepInEx\plugins\DspCompanion` 폴더를 지웁니다. 동료가 지어 둔 건물은 그대로 남습니다.

## 빠른 시작

1. 착륙 안내가 끝나면 고체 행성의 빈 땅에 서서 **F7 → 동료 부르기**를 누릅니다.
2. **목표 바꾸기 → 스피어 완공 → 이 목표로 정하기**를 누릅니다.
3. 창을 닫아도 동료는 계속 일합니다.

건설 메뉴의 일곱 번째 칸이 비어 있으면 F7로 동료 창을 열 수 있습니다. 그 칸에 건물이 표시되거나 해체·업그레이드 중이면 건설 메뉴를 닫고 누르세요.

이미 진행한 세이브에서도 부를 수 있습니다. **목표 바꾸기**에서 **공장 건설**, **기술 연구**, **물품 확보**도 고를 수 있습니다.

## 쓰기 전에 알아 둘 점

| 상황 | 주의할 점 |
|---|---|
| 다크 포그 | 실제 공격 뒤 복구는 시험하지 않았습니다. 켜진 세이브는 권하지 않습니다 |
| 플레이어가 시작 행성을 떠남 | 완공 시간이 1.2.9보다 짧아지지 않았습니다. 초반에 떠나면 원유를 캘 자리를 찾지 못해 연구가 멈출 수 있습니다 |
| 시작 항성계에 규소 광석이 아주 적음 | 시뮬레이터에서 50시간 안에 완공하지 못합니다 |
| 플레이어가 지은 채굴기 | 첫 두 시간은 연결해도 거의 쓰지 않거나 연결하지 않을 수 있습니다 |
| 다른 항성계의 채굴 | 시뮬레이터에서는 자원이 시작 행성까지 도착했습니다. 실제 게임에서는 아직 확인하지 못했습니다 |
| 다른 행성의 생산 라인 건설 | 기능을 넣었지만 끝까지 되는 것은 아직 확인하지 못했습니다 |
| 시작 행성의 빈 땅 부족 | 일부 세계에서는 약 24시간부터 큰 생산 라인을 더 놓지 못합니다 |

전체 목록은 [시험 결과](docs/test-results.ko.md#남아-있는-문제)에 있습니다.

## 처음 12시간

플레이어가 먼저 채굴기 네 대를 지었습니다. 시뮬레이터에서 버전마다 다섯 세계를 3회씩 돌린 총 15회의 평균입니다.

| 항목 | 1.2.9 | 1.3.0 |
|---|---:|---:|
| 기계 수 | 115대 | 249대 |
| 에너지 매트릭스 생산량 | 9,438개 | 33,081개 |
| 구조 매트릭스 생산량 | 118개 | 2,799개 |

## 얼마나 걸리나

시뮬레이터에서 새 게임부터 반지름 4,000m인 스피어 한 겹을 완성하기까지 걸린 게임 시간입니다. 실제 게임에서 처음부터 완공까지는 확인하지 못했습니다.

| 버전과 플레이어 위치 | 시드 91877561 | 시드 20261212 |
|---|---:|---:|
| 1.3.0 · 시작 행성에 남음 | 30.3시간 | 29.0시간 |
| 1.3.0 · 다른 행성에 있음 | 42.1시간 | 39.4시간 |
| 1.2.9 · 다른 행성에 있음 | 39.5시간 | 40.0시간 |

**플레이어가 시작 행성을 떠났을 때 1.3.0은 1.2.9보다 빠르지 않았습니다.** 시드 91877561에서는 약 2시간 37분 늦었고 시드 20261212에서는 약 40분 빨랐습니다.

조건마다 각 세계에서 한 번씩만 돌려 몇 시간 차이는 우연일 수 있습니다. ‘다른 행성에 있음’ 두 줄은 서로 비교하려고 예전 시뮬레이터로 쟀고, ‘시작 행성에 남음’은 연료와 드론 에너지 등을 실제 게임에 맞춘 시뮬레이터로 쟀습니다. 그래서 첫 줄은 나머지 두 줄과 바로 비교할 수 없습니다. 이 조건으로 1.2.9는 재지 않았습니다.

## 개인정보

네트워크에 접속하지 않습니다. 게임 시각과 목표, 작업 상황, 관련 물품 번호를 `BepInEx\config\DspCompanion\companion-events.tsv`에 남기며, 이 파일은 PC 밖으로 나가지 않습니다. 설정 파일에서 `LocalDiagnostics = false`로 끌 수 있습니다.

## 소스에서 빌드하기

Windows의 .NET Framework 4.x 64비트 컴파일러(`csc.exe`)와 BepInEx를 설치한 게임 폴더가 필요합니다. 게임 폴더 경로를 입력해 빌드합니다.

```powershell
.\Build.ps1 -GameRoot (Read-Host "게임 폴더 경로")
```

결과는 `bin\DspCompanion.dll`에 생깁니다. 게임 폴더에는 아무것도 쓰지 않습니다. 배포용 ZIP은 `.\Pack.ps1`로 만듭니다. 이 저장소에는 게임 파일이나 게임 코드가 들어 있지 않습니다.

## 문제를 발견하면

[Issues](https://github.com/chance496/DspCompanion/issues/new/choose)에 게임과 모드 버전, 시드, 무엇을 하던 중이었는지를 적고 아래 폴더의 `Player.log`를 붙여 주세요. 게임을 다시 켠 뒤라면 `Player-prev.log`입니다.

```text
%USERPROFILE%\AppData\LocalLow\Youthcat Studio\Dyson Sphere Program
```

로그에는 폴더 경로가 들어 있습니다. 공개하고 싶지 않은 이름이 보이면 지우고 올리세요. 뜻을 알기 어려운 대사는 그대로 옮겨 적어 주세요.

## 라이선스와 고지

[MIT 라이선스](LICENSE)입니다. 다른 사람의 공개 코드와 자료를 쓴 부분은 [THIRD-PARTY-NOTICE.txt](THIRD-PARTY-NOTICE.txt)에 적었습니다. 이 저장소의 코드는 AI 도구로 작성했습니다.

Youthcat Studio, Gamera Games와 관계없는 비공식 모드입니다.

## English summary

DSP Companion adds one NPC teammate to single-player Dyson Sphere Program. It has its own backpack and energy, and it walks, flies, mines, builds, researches and talks. Told to "complete the sphere", it works from the first miner towards one full Dyson sphere layer, alone or next to you.

- **Language:** the interface and all dialogue are Korean only.
- **Rules:** it pays for every building, uses real construction drones and energy, and starts with the same items as a new player. It never dismantles your buildings. Unlike you, it walks through buildings and across water by default, cannot charge at wireless power towers and is not attacked by the Dark Fog. On planets you are not on, the mod uses its own checks and estimates for routes, ground and drones.
- **New in 1.3.0:** loading a save made while the companion was building the parts of its first cargo station no longer stops the factory for hours. If you use 1.2.9, please update.
- **Tested with:** game 0.10.35.29659, BepInEx 5.4.23.6, Windows. Other mods and multiplayer are untested.
- **Install:** back up your whole save folder (the companion's records are in its `DspCompanion` subfolder), install BepInEx 5 (x64), then merge the `BepInEx` folder of the release ZIP into the game folder. Press **F7** in the game.
- **Known limits:** the time to finish a sphere was measured in a simulator that runs the game's factory code without graphics; nobody has played a whole game to the end with it yet. Home systems with very little silicon do not finish within 50 in-game hours. If you leave the home planet before its first interstellar station stands, the companion may find no place for oil and research can stop. Mining in other star systems is proven in the simulator only. Saves with the Dark Fog are not recommended.
- **Privacy:** no network access.
