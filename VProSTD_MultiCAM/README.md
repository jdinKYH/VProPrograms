# VProSTD_MultiCAM

GigE 카메라 4대와 검사 Job(ToolBlock `.vpp`) 4개를 함께 쓰는 VisionPro 검사 프로그램.
VProSTD(카메라 1대)를 복사해서 만들었고, VProSTD 의 안전 규칙(바이트 확인 후 경고, 안전한 저장, 종료 시 카메라 해제)을 그대로 따른다.
작업 기록과 시험 결과는 `WORKLOG.md` 참고.

| 문서 | 내용 |
|---|---|
| [docs/PRD.md](docs/PRD.md) | 제품 요구사항 (범위, 기능·비기능 요구사항, 미정 사항, 현재 상태) |
| [docs/DESIGN.md](docs/DESIGN.md) | 상세설계서 (구조, 클래스, 시퀀스, 취득·판정·오류 처리, 데이터 형식, 화면, 스레드, 메모리) |
| [docs/IMPLEMENTATION_GUIDE.md](docs/IMPLEMENTATION_GUIDE.md) | 구현 가이드 (빌드, 코드 규칙, Job 작성 규칙, 시험, 자주 하는 변경, 문제 해결) |
| [EQUIPMENT_TEST.md](EQUIPMENT_TEST.md) | 장비 PC 카메라 4대 시험 순서 |
| `메뉴얼/VProSTD_MultiCAM_사용자_메뉴얼` (.md / .html / .docx) | 사용자(작업자)용: RUN 탭 화면, 작업 순서, 이상할 때 |
| `메뉴얼/VProSTD_MultiCAM_엔지니어_메뉴얼` (.md / .html / .docx) | 엔지니어용: 설치, SYSTEM·CONNECT CAMERA·RECIPE 탭, Job 작성 규칙, 결과 파일, 메모리, 메시지별 조치 |

매뉴얼은 `.md` 가 원본이다. 고친 뒤 `메뉴얼/tools` 에서 `npm run html`, `npm install` 후 `npm run docx` (docx 는 Word 로 열어 목차 업데이트 후 저장).

> **지금 상태: 0~6단계 완료** - 4카메라 Core, 검사 진행, 시험 카메라, 4분할 화면, 카메라 소프트웨어 트리거 취득, 메모리·시간 로그, 장시간 시험(시험 카메라 30분).
> 남은 일: 사용자 화면 확인(WORKLOG "화면 확인 항목"), 장비 PC 카메라 4대 시험·8시간 이상 장시간 시험 (나중에).

```
[채널 1~4]  카메라 n 취득 (AcqFifo, 코드로 연결)
              → CAMn.vpp ToolBlock.Inputs["InputImage"] → Run() → 판정(CogResultsAnalysisTool) → 채널 n OK/NG
AUTO RUN  : 4채널이 한 회차씩 같이 (동시 취득 → 병렬 Run → 화면 → 기록)
RUN ONCE  : 채널마다 따로
```

## 확정한 설계 (요약)

| 항목 | 내용 |
|---|---|
| 판정 | 채널별 판정만 (전체 판정 없음, 회차 번호 Seq 로 묶을 수 있게 기록) |
| 실행 | RUN ONCE = 채널별, AUTO RUN = 4채널 같이 |
| 레시피 | `<Recipe Path>/<이름>/CAM1~4.vpp` + `recipe.xml` (채널별 사용·노출·판정 툴·화면 Record·이미지 폴더) |
| 카메라 | `system.xml` 채널별 (시리얼로 고정, 사용 여부, PixelX/Y, 제한 시간) |
| 트리거 | 지금은 소프트웨어 (멈춘 제품). 나중에 PLC 신호 1개로 4대 하드웨어 트리거 → `ICycleTrigger` 자리 |
| 화면 | CONNECT CAMERA·RUN 4분할, 칸 더블클릭 = 확대. 결과표: 4분할은 최근 값(세로), 확대하면 이력 |
| 로그 | 하나 (`[CAM2]` 머리말). CSV·이미지는 채널별 |

## 0단계 시험 결과 (`ThreadTest/`)

장비 PC, GigE 1대로 확인 (2026-12-01).

- AcqFifo / FrameGrabber 는 COM 객체가 아니다. 화면 스레드에서 연 카메라를 작업 스레드에서 취득해도 화면 스레드와 무관하게 동작한다
  → **채널 전용 스레드 없이 작업 스레드(Task) + 채널 잠금**으로 만든다.
- 다른 스레드에서 카메라를 열어도 된다 → 시작할 때 자동 연결은 화면을 멈추지 않게 뒤에서 한다.
- `StartAcquire` 를 2번 하고 두 번째만 받으면 첫 요청 이미지가 남는다. `Flush` 로 지워진다
  → 취득 실패·시간 초과·STOP·노출 변경 뒤에는 반드시 `Flush`.
- 숨기거나 가린 Display 로도 결과 이미지(`CreateContentBitmap`)가 똑같이 만들어진다 → 확대는 나머지 칸을 숨기는 방식.
  1장(1920x1200) 약 33ms, 화면 스레드에서만 가능 → 결과 이미지 "NG 만 저장" 설정을 둔다.
- 취득 방식 (시험 G·H): VisionPro Manual 트리거는 1장마다 촬영을 시작·정지해서 느리다 (408ms).
  트리거 모델 Auto + 카메라 `TriggerMode=On`, `TriggerSource=Software` → `TriggerSoftware` 명령으로 찍으면 1장당 약 180ms 줄어든다 (227ms)
  → **MultiCAM 은 카메라 소프트웨어 트리거로 취득**한다 (카메라 설정을 못 바꾸면 Manual). 바꾼 카메라 설정은 연결을 끊을 때 원래 값으로 되돌린다.
  나중에 PLC 하드웨어 트리거는 `TriggerSource` 만 Line 으로 바꾸면 같은 구조다.
- 시험 PC 의 카메라 랜 어댑터가 100Mbps 라 전송만 1장 약 200ms 였다. **장비는 카메라를 1Gbps 랜카드(가능하면 카메라마다 포트 1개)에 연결하고 Jumbo 프레임(9014)을 켠다.**

## 화면

모든 탭이 4채널용이다. 탭 페이지는 칸이 4개라 디자이너 없이 코드로 만든다 (`MainForm` 의 타이틀 바·탭 버튼은 디자이너).

| 탭 | 내용 |
|---|---|
| 타이틀 바 | CAM1~4 표시등 (연결 = 초록, 사용 안 함 = 흐림), PLC, Recipe, 시계 |
| RUN | 4분할 칸: 판정(OK/NG/ERROR/OFF)·시간·카운트·**RUN ONCE**·확대. 아래 결과 표 4개 (최근 값: 항목/종류/값).<br>칸 제목줄 더블클릭 또는 ⤢ = 확대 → 그 채널 이력 표가 아래 전체 너비로. 오른쪽: AUTO RUN / STOP / COUNT RESET / MODEL LOAD, 채널별 카운트, Log 하나 |
| RECIPE | CAM1~4 선택 → 그 채널 설정(사용 / 판정 툴 이름 / 화면 Record)과 ToolBlock 편집 화면 1개. 오른쪽: 레시피(폴더) 목록, LOAD / NEW / COPY / DELETE / SAVE / SAVE AS / IMPORT |
| CONNECT CAMERA | 4분할 칸: 카메라 선택 / CONNECT / TRIGGER / LIVE / 노출 / SAVE, File Mode 면 IMAGE / FOLDER. 오른쪽: SEARCH / CONNECT ALL / TRIGGER ALL / File Mode |
| SYSTEM | 경로 5개, 이미지 저장(BMP/JPG, 원본·결과 각각 "NG 만"), 자동 연결, 동시 검사, 연속 오류 정지, 응답 제한 시간, 채널 표(이름·사용·PixelX/Y·제한 ms·Packet) |

- 결과 표의 Out 값이 True/False 면 초록/빨강으로 보인다. CogResultsAnalysisTool 에는 항목별 판정이 없으므로, 기준을 넘었는지 보려면 Job 에 Output 식(예: `WIDTH_OK`)을 만든다.
- 검사(AUTO RUN / RUN ONCE) 중에는 탭 이동·종료가 막힌다. 응답 없음이 나면 프로그램을 다시 시작해야 한다.

## 운영 규칙 (VProSTD 와 같음 + 추가)

1. 출처를 모르는 vpp 파일은 레시피에 넣지 않는다.
2. 장비 PC 에서는 QuickBuild / VProSTD 등 카메라를 쓰는 프로그램을 먼저 종료한다.
3. 카메라는 이 프로그램을 종료해야 해제된다.
4. **이 프로그램은 한 번에 하나만 실행된다** (두 번째 실행은 막음, `Program.cs` Mutex).
5. 데이터 경로(레시피·로그·결과)는 VProSTD 와 따로 둔다 (레시피 구조가 다름).
6. **[안전] RECIPE 탭 편집 화면은 그 탭이 보일 때만 ToolBlock 에 연결한다.** 연결된 채로 검사가 작업 스레드에서 같은 ToolBlock 을 실행하면
   편집 화면이 화면 스레드를 기다려 멈출 수 있다 (5단계 시험에서 발견). 이 규칙을 바꾸지 말 것.

## 메모리·시간 로그 (6단계)

- AUTO 시작·정지 때와 `MemoryLogMinutes`(system.xml, 기본 10분)마다 로그에 남긴다.
  - `MEM: 회차 n - 메모리 .. MB (.NET .. MB, 정리 n회), 핸들 .., GDI .., USER ..`
  - `AUTO: 회차 n, 취득 평균 .. ms (최대 ..), 검사까지 평균 .. ms (최대 ..), 화면 포함 1회차 .. ms`
- **메모리 정리** (`MemoryCollectMB`, 기본 1500, 0 = 끔): 검사 뒤 프로그램 메모리가 이 값을 넘으면 작업 스레드에서 .NET 메모리 정리를 한다.
  VisionPro 이미지는 .NET 밖의 메모리라 .NET 이 정리를 늦게 해서, 정리하지 않으면 이미지가 수 GB 쌓였다 (장시간 시험 최고 5GB).
- 장비 PC 시험 순서: [`EQUIPMENT_TEST.md`](EQUIPMENT_TEST.md)

## VProSTD 와 같은 내용의 파일

한쪽에서 버그를 고치면 다른 쪽도 맞춘다.

| 파일 | 상태 |
|---|---|
| `Core/VppFile.cs`, `Core/VppInspector.cs`, `Core/EngineerPassword.cs`, `Core/ImageSources.cs` | 같음 |
| `Controls/StatusLamp.cs`, `Controls/CountCard.cs`, `Theme.cs`, `Pages/PasswordForm.cs` | 같음 (CountCard 는 지금 쓰지 않음) |
| `Core/ResultsAnalysisReader.cs`, `Core/InspectionResult.cs` | 같음 + 항목 종류(In/Out) 추가 |
| `Core/JobRunner.cs` | 판정·Record 는 같음. PixelX/Y·판정 툴·화면 Record 를 인자로 받음, `GetScriptErrors` |
| `Core/CameraSources.cs` | `CognexCameraSource` 는 같음 + 티켓 취득·Flush, 채널용 `Open` |
| `Core/SystemSettings.cs`, `Core/ResultLogger.cs`, `Core/Recipe.cs`(IMPORT 용 읽기만), `Pages/RecipeSelectForm.cs`, `MainForm.*` | MultiCAM 용으로 바뀜 |
| `Core/LogKind.cs`, `Core/ResourceUsage.cs`, `Core/MultiRecipe.cs`, `Core/CameraChannel.cs`, `Core/MultiVisionApp.cs`, `Core/Triggers.cs`, `Core/RunCoordinator.cs`, `Core/FakeCameraSource.cs`,<br>`Controls/Ui.cs`, `QuadPanel.cs`, `CameraView.cs`, `ChannelRunView.cs`, `ChannelResultTable.cs`, `Pages/RunPage.cs`, `CameraPage.cs`, `RecipePage.cs`, `SystemPage.cs` | MultiCAM 만 (VProSTD 의 VisionApp·디자이너 페이지는 지움) |

## 시험 카메라 (카메라 없이 시험)

`system.xml` 채널의 `Type` 을 `Fake` 로 하고 `Fake` 를 넣으면 이미지 파일을 돌려주는 시험 카메라로 연결된다. 실제 장비에서는 쓰지 않는다.

```xml
<Type>Fake</Type>
<Fake>
  <ImagePath>D:\시험이미지</ImagePath>  <!-- 파일 또는 폴더 -->
  <DelayMs>400</DelayMs>               <!-- 1장 취득 시간 -->
  <FailEvery>0</FailEvery>             <!-- n 번째마다 실패 -->
  <FailFrom>0</FailFrom>               <!-- n 번째부터 계속 실패 (케이블 빠짐) -->
  <HangFrom>0</HangFrom>               <!-- n 번째에서 멈춤 (응답 없음) -->
</Fake>
```

## 빌드

```
"C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" VProSTD_MultiCAM.csproj -p:Configuration=Debug -p:Platform=x64
```
→ `bin\x64\Debug\VProSTD_MultiCAM.exe`. `VProSTD_MultiCAM.sln` 에는 시험 프로그램 `ThreadTest` 도 들어 있다.

## 구현 순서

0. 스레드 확인 시험 (`ThreadTest`) - 완료 (시험 G·H 로 취득 방식 정함)
1. 프로젝트 복사·이름 변경·빌드, Mutex - 완료
2. Core (완료): 채널 설정, 폴더 레시피·IMPORT, `CameraChannel`, JobRunner 수정, 로그 잠금·채널별 CSV
3. `ICycleTrigger`(Software), `RunCoordinator`, Flush, 연속 오류 정지, 응답 제한 시간, Seq - 완료
4. `FakeCameraSource` 로 동시 실행·오류·STOP·종료 시험 - 완료
5. 4분할 화면(확대) → CONNECT CAMERA → RUN → RECIPE·SYSTEM - 완료 (화면 확인은 사용자)
6. 장시간 시험(시험 카메라, 이 PC) - 완료, 메모리·시간 로그, 메모리 정리, 장비 PC 시험 순서(`EQUIPMENT_TEST.md`) - 완료
   → **남은 일: 화면 확인 반영, 장비 PC 시험(카메라 4대)** (사용자)
