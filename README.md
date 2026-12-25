# DSP Companion

Dyson Sphere Program 싱글플레이에 **같이 공장을 짓는 동료 한 명**을 더하는 모드입니다.

동료는 자기 가방과 에너지를 가지고 걷고, 날고, 광석을 캐고, 공장을 짓고, 연구합니다. "스피어 완공"을 맡기면 첫 채굴기부터 다이슨 스피어 한 겹까지 스스로 진행합니다. 그동안 옆에서 같이 지어도 되고, 다른 일을 해도 됩니다.

> 화면과 대사는 한국어만 지원합니다. For other readers: [English summary](#english-summary)

![공장에서 일하는 동료와 동료 창](docs/images/companion.png)

- [설치](#설치)
- [빠른 시작](#빠른-시작)
- [사용 설명서](docs/guide.ko.md)
- [시험 결과](docs/test-results.ko.md)
- [변경 내역](CHANGELOG.md)

## 무엇을 하나

| 목표 | 동료가 하는 일 |
|---|---|
| **스피어 완공** | 연구, 생산, 다른 행성 개척, 로켓과 솔라세일 생산까지 맡아 다이슨 스피어 한 겹을 짓습니다 |
| **공장 건설** | 고른 물건의 생산 공장을 분당 목표량에 맞춰 짓습니다 |
| **기술 연구** | 고른 기술을 선행 기술부터 연구합니다 |
| **물품 확보** | 고른 물건을 정한 수량만큼 구해서 가져다줍니다 |

일하는 동안 이렇게 함께합니다.

- 부르면 오고, 따라오고, 물건을 주고받습니다.
- 플레이어가 건설 예정으로 놓은 것을 같이 짓습니다.
- 플레이어 상자와 물류탑에 남는 물건을 함께 씁니다. 어디까지 쓸지는 설정에서 고릅니다.
- 전력이 모자라거나 재료가 끊긴 설비를 찾아 돕습니다. 플레이어가 지은 설비도 포함합니다.
- 상황에 맞춰 말을 겁니다. 대사는 약 3,400줄이고, 말수는 줄이거나 끌 수 있습니다.

## 게임 규칙

동료도 플레이어와 같은 조건으로 일합니다.

- 새 게임을 시작한 플레이어와 똑같은 시작 물품으로 합류합니다.
- 건물값을 모두 내고, 건설 드론과 기체 에너지를 쓰고, 이동 시간도 그대로 듭니다.
- 배치 판정, 기술 해금, 물류 운송은 게임의 규칙을 따릅니다.
- 플레이어가 지은 건물은 철거하지 않습니다.

플레이어와 다른 점은 세 가지입니다.

- 걸을 때 건물에 걸리지 않고 지나갑니다. 설정 파일의 `IgnoreBodyCollisions`로 끌 수 있습니다.
- 플레이어가 없는 행성에서는 동료의 모습을 그리지 않습니다. 비행 시간, 에너지, 재료를 계산해서 그 행성의 공장에 짓습니다.
- 다크 포그가 동료를 공격하지 않습니다.

## 필요한 것

| 항목 | 시험한 버전 |
|---|---|
| Dyson Sphere Program (Windows) | 0.10.35.29659 |
| [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (Windows x64) | 5.4.23.6 |

다른 게임 버전, 다른 모드, 멀티플레이 모드(Nebula)와 함께 쓰는 것은 시험하지 않았습니다.

## 설치

1. **세이브를 백업합니다.** 보통 `문서\Dyson Sphere Program\Save`에 있습니다.
2. BepInEx 5(Windows x64)를 게임 폴더에 풀고, 게임을 한 번 켰다가 끕니다.
3. [Releases](https://github.com/chance496/DspCompanion/releases)에서 `DSPCompanion-1.2.9.zip`을 받아, 안에 든 `BepInEx` 폴더를 게임 폴더에 합칩니다.
4. 아래 위치에 파일이 있으면 끝입니다.

```text
게임 폴더\BepInEx\plugins\DspCompanion\DspCompanion.dll
```

**업데이트**는 게임을 끄고 같은 위치에 덮어쓰면 됩니다. **제거**는 `BepInEx\plugins\DspCompanion` 폴더를 지우면 됩니다. 동료만 사라지고 지어 둔 건물은 그대로 남습니다.

## 빠른 시작

1. 착륙 안내가 끝나면 빈 땅에 서서 **F7 → 동료 부르기**를 누릅니다.
2. **스피어 완공 → 이 목표로 정하기**를 누릅니다.
3. 창을 닫아도 동료는 계속 일합니다.

건설 메뉴를 펼쳐 두면 F7이 그 분류의 일곱 번째 건물을 고릅니다. 그때는 안내가 나오니 메뉴를 닫고 누르세요.

이미 진행한 세이브에서도 부를 수 있습니다. 있는 공장을 살펴보고 모자란 것부터 짓습니다.

## 쓰기 전에 알아 둘 점

| 문제 | 어떻게 되나 |
|---|---|
| 규소가 아주 적은 시드(성계 안에 규소 광맥 무리가 하나뿐) | 게임 시간 50시간 안에 스피어를 끝내지 못합니다. 조사한 500개 시드 가운데 7~17%입니다 |
| 다크 포그가 켜진 세이브 | 아직 권하지 않습니다. 부서진 시설을 스스로 다시 짓지 못할 수 있습니다 |
| 큰 공장에서 "공장 건설", "기술 연구", "물품 확보"를 따로 시킬 때 | 재고에 있는 물건은 가져다주지만, 새로 만들어야 하면 멈출 수 있습니다. "스피어 완공"을 다시 고르면 이어서 일합니다 |
| 큰 공장에서 새 공장을 계획할 때 | 잠깐(시험에서 최대 0.06초) 멈칫할 수 있습니다 |

전체 목록은 [시험 결과](docs/test-results.ko.md#남아-있는-문제)에 있습니다.

## 얼마나 걸리나

새 게임부터 다이슨 스피어 한 겹(반지름 4,000)을 완성할 때까지의 **게임 시간**입니다. 화면 없이 게임 코드를 돌리는 시험용 시뮬레이터에서 쟀습니다.

| 조건 | 시드 91877561 | 시드 20261212 |
|---|---|---|
| 플레이어가 같은 행성에 있음 | 38.8시간 | 33.6시간 |
| 플레이어가 떠나 있음 | 39.5시간 | 40.0시간 |

이 두 시드에 맞춰 조정했습니다. 앞선 빌드로 돌린 다른 시드 다섯 개는 35.5~45.1시간이었습니다. 실제 게임에서는 새 게임 2시간과 기존 세이브 5시간까지만 시험했습니다.

## 개인정보

네트워크에 접속하지 않습니다. 작업 종류와 게임 시각을 `BepInEx\config\DspCompanion\companion-events.tsv`에 남기며, 이 파일은 PC 밖으로 나가지 않습니다. 설정 파일에서 `LocalDiagnostics = false`로 끌 수 있습니다.

## 소스에서 빌드하기

Windows의 .NET Framework 4.x 64비트 컴파일러(`csc.exe`)와, BepInEx를 설치한 게임 폴더가 필요합니다.

```powershell
.\Build.ps1 -GameRoot 'D:\Games\Dyson Sphere Program'
```

결과는 `bin\DspCompanion.dll`에 생깁니다. 게임 폴더에는 아무것도 쓰지 않습니다. 배포용 ZIP은 `.\Pack.ps1`로 만듭니다. 이 저장소에는 게임 파일이나 게임 코드가 들어 있지 않습니다.

## 문제를 발견하면

Issues에 게임 버전, 시드, 무엇을 하던 중이었는지를 적고 아래 폴더의 `Player.log`를 붙여 주세요. 게임을 다시 켠 뒤라면 `Player-prev.log`입니다.

```text
%USERPROFILE%\AppData\LocalLow\Youthcat Studio\Dyson Sphere Program
```

로그에는 폴더 경로가 들어 있습니다. 공개하고 싶지 않은 이름이 보이면 지우고 올리세요. 뜻을 알기 어려운 대사는 그대로 옮겨 적어 주세요.

## 라이선스와 고지

[MIT 라이선스](LICENSE)입니다. 다른 사람의 공개 코드와 자료를 쓴 부분은 [THIRD-PARTY-NOTICE.txt](THIRD-PARTY-NOTICE.txt)에 적었습니다. 이 저장소의 코드는 AI 도구로 작성했습니다.

Youthcat Studio, Gamera Games와 관계없는 비공식 모드입니다.

## English summary

DSP Companion adds one NPC teammate to single-player Dyson Sphere Program. It has its own backpack and energy, and it walks, flies, mines, builds, researches and talks. Told to "complete the sphere", it plays from the first miner to one full Dyson sphere layer, alone or next to you.

- **Language:** the interface and all dialogue are Korean only.
- **Rules:** it pays for every building, uses real construction drones and energy, and starts with the same items as a new player. It never dismantles your buildings. Unlike you, it walks through buildings, is not drawn on planets you are not on, and is not attacked by the Dark Fog.
- **Tested with:** game 0.10.35.29659, BepInEx 5.4.23.6, Windows. Other mods and multiplayer are untested.
- **Install:** back up your saves, install BepInEx 5 (x64), then merge the `BepInEx` folder of the release ZIP into the game folder. Press **F7** in the game.
- **Known limits:** seeds with a single silicon deposit in the home system do not finish within 50 in-game hours, and saves with the Dark Fog are not recommended yet.
- **Privacy:** no network access.
