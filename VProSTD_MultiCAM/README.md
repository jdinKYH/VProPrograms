# VProSTD_MultiCAM

GigE 카메라 4대와 검사 Job(ToolBlock `.vpp`) 4개를 함께 쓰는 VisionPro 검사 프로그램.
VProSTD(카메라 1대)를 복사해서 만들었고, VProSTD 의 안전 규칙(바이트 확인 후 경고, 안전한 저장, 종료 시 카메라 해제)을 그대로 따른다.
작업 기록과 시험 결과는 `WORKLOG.md` 참고.

> **지금 상태: 4단계 완료** - 4카메라 Core(채널 설정, 폴더 레시피, CameraChannel, MultiVisionApp, 채널별 기록)와
> 검사 진행(RunCoordinator: AUTO 동기 회차, 채널별 RUN ONCE, 연속 오류 정지, 응답 없음), 시험 카메라(FakeCameraSource)를 만들었다.
> 화면은 아직 VProSTD 그대로(카메라 1대)이고, 새 Core 는 5단계에서 화면과 연결한다.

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

## 운영 규칙 (VProSTD 와 같음 + 추가)

1. 출처를 모르는 vpp 파일은 레시피에 넣지 않는다.
2. 장비 PC 에서는 QuickBuild / VProSTD 등 카메라를 쓰는 프로그램을 먼저 종료한다.
3. 카메라는 이 프로그램을 종료해야 해제된다.
4. **이 프로그램은 한 번에 하나만 실행된다** (두 번째 실행은 막음, `Program.cs` Mutex).
5. 데이터 경로(레시피·로그·결과)는 VProSTD 와 따로 둔다 (레시피 구조가 다름).

## VProSTD 와 같은 내용의 파일

한쪽에서 버그를 고치면 다른 쪽도 맞춘다. (2단계부터 바뀌는 파일은 표시)

| 파일 | 상태 |
|---|---|
| `Core/VppFile.cs`, `Core/VppInspector.cs`, `Core/ResultsAnalysisReader.cs`, `Core/EngineerPassword.cs`, `Core/ImageSources.cs`, `Core/InspectionResult.cs` | 같음 |
| `Controls/StatusLamp.cs`, `Controls/CountCard.cs`, `Theme.cs`, `Pages/PasswordForm.cs` | 같음 |
| `Core/JobRunner.cs` | 채널 설정용 `Run`(PixelX/Y·판정 툴·화면 Record) 과 `GetScriptErrors` 추가 |
| `Core/CameraSources.cs`, `Core/SystemSettings.cs`, `Core/ResultLogger.cs` | 2단계에서 4카메라용을 덧붙임 (옛 부분은 5단계에서 지움) |
| `Core/Recipe.cs`, `Core/VisionApp.cs` | 1단계 화면용. 5단계에서 `MultiRecipe.cs`, `MultiVisionApp.cs` 로 바꾸고 지움 |
| `Core/MultiRecipe.cs`, `Core/CameraChannel.cs`, `Core/MultiVisionApp.cs`, `Core/Triggers.cs`, `Core/RunCoordinator.cs`, `Core/FakeCameraSource.cs` | 새 파일 (MultiCAM 만) |
| `Pages/*`, `MainForm.*` | 5단계부터 4분할로 다시 만듦 |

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

0. 스레드 확인 시험 (`ThreadTest`) - 완료 (시험 G 카메라 설정 확인은 진행 중)
1. 프로젝트 복사·이름 변경·빌드, Mutex - 완료
2. Core (완료): 채널 설정, 폴더 레시피·IMPORT, `CameraChannel`, JobRunner 수정, 로그 잠금·채널별 CSV
3. `ICycleTrigger`(Software), `RunCoordinator`, Flush, 연속 오류 정지, 응답 제한 시간, Seq - 완료
4. `FakeCameraSource` 로 동시 실행·오류·STOP·종료 시험 - 완료
5. **4분할 화면(확대) → CONNECT CAMERA → RUN → RECIPE·SYSTEM** ← 다음
6. 저장 정책, 장시간 시험, 문서, 장비 PC 시험
