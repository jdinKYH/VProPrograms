# VProSTD_MultiCAM 상세설계서

| 항목 | 내용 |
|---|---|
| 기준 | 2026-12-01, `vpromulticam` 브랜치 커밋 7a48235 |
| 관련 문서 | [PRD](PRD.md), [구현 가이드](IMPLEMENTATION_GUIDE.md), [작업 기록](../WORKLOG.md) |

---

## 1. 구조 개요

```
┌──────────────────────────── 화면 (화면 스레드) ────────────────────────────┐
│ MainForm  ─ 타이틀 바, 탭, 엔지니어 모드, 자동 연결, 종료                   │
│ Pages     ─ RunPage / CameraPage / RecipePage / SystemPage (코드로 만듦)     │
│ Controls  ─ QuadPanel, ChannelRunView, CameraView, ChannelResultTable, Ui   │
└───────────────┬──────────────────────────────────────┬─────────────────────┘
                │ 부르기 (await)                        │ 이벤트 (BeginInvoke 로 받음)
┌───────────────▼──────────────────── Core (화면 코드 없음) ──────────────────┐
│ RunCoordinator   AUTO RUN / RUN ONCE 진행, 제한 시간, 연속 오류, Seq        │
│   └ ICycleTrigger (SoftwareCycleTrigger)   회차 이미지 받기                 │
│ MultiVisionApp   설정·레시피·채널 4개·기록·카메라 연결·종료 정리             │
│   ├ CameraChannel ×4   카메라 + Job + 채널 설정 + 카운트 + 채널 잠금         │
│   │   ├ ICameraSource (CognexCameraSource / FakeCameraSource)               │
│   │   ├ JobRunner     ToolBlock 실행·판정·결과 읽기                         │
│   │   └ FileImageSource  File Mode 이미지                                  │
│   ├ ResultLogger   로그·CSV·이미지 파일 (파일 잠금)                          │
│   └ MultiRecipeManager / SystemSettings   recipe.xml / system.xml          │
│ ResourceUsage    메모리·핸들 로그, 메모리 정리                              │
│ VppFile / VppInspector / ResultsAnalysisReader / EngineerPassword           │
└────────────────────────────────────────────────────────────────────────────┘
```

원칙

1. **화면과 Core 분리**: Core 에는 화면 코드가 없다. 시험 프로그램은 Core 만으로 AUTO / RUN ONCE 를 돌린다.
2. **채널 단위 격리**: 카메라·Job·노출은 `CameraChannel` 메서드로만 다루고, 메서드 안에서 채널 잠금을 건다. 다른 채널끼리는 동시에 돈다.
3. **작업 스레드는 예외를 던지지 않는다**: 오류는 `InspectionResult.IsError` 로 돌려준다.
4. **화면 스레드는 기다리지 않는다**: `await` 만 쓰고 `Wait()` / `.Result` 를 쓰지 않는다.

---

## 2. 파일 구성

| 폴더 / 파일 | 내용 |
|---|---|
| `Program.cs` | 시작점. Mutex(`Global\VProSTD_MultiCAM_SingleInstance`)로 한 번만 실행, 처리되지 않은 예외 알림 |
| `MainForm.cs` / `.Designer.cs` | 타이틀 바·탭 버튼(디자이너), CAM1~4 표시등·페이지(코드) |
| `Theme.cs` | 색 (다크 테마, OK 초록 / NG 빨강) |
| `Core/MultiVisionApp.cs` | 프로그램 중심 객체 |
| `Core/CameraChannel.cs` | 채널 1개 |
| `Core/CameraSources.cs` | `ICameraSource`, `CognexCameraSource`, `CameraInfo` |
| `Core/FakeCameraSource.cs` | 시험 카메라 |
| `Core/Triggers.cs` | `ICycleTrigger`, `SoftwareCycleTrigger`, `CycleImage`, `TriggerModes` |
| `Core/RunCoordinator.cs` | `RunCoordinator`, `ChannelRunResult`, `CycleResult` |
| `Core/JobRunner.cs` | ToolBlock 실행·판정 |
| `Core/InspectionResult.cs` | 검사 1회 결과 |
| `Core/ResultsAnalysisReader.cs` | `CogResultsAnalysisTool` 찾기·항목 읽기 |
| `Core/ResultLogger.cs` | 로그·CSV·이미지 쓰기 |
| `Core/SystemSettings.cs` | `SystemSettings`, `ChannelSettings`, `FakeCameraOptions`, `CameraTypes` |
| `Core/MultiRecipe.cs` | `ChannelRecipe`, `MultiRecipeSettings`, `MultiRecipeManager` |
| `Core/Recipe.cs` | VProSTD 레시피 설정 읽기 (IMPORT 용) |
| `Core/ResourceUsage.cs` | 메모리·핸들·GDI 로그, 메모리 정리 |
| `Core/ImageSources.cs` | `FileImageSource` (파일 / 폴더 / idb·cdb) |
| `Core/VppFile.cs`, `VppInspector.cs` | vpp 불러오기·저장·정리, 바이트 확인 |
| `Core/EngineerPassword.cs` | 엔지니어 비밀번호 (Salt + Hash) |
| `Core/LogKind.cs` | 로그 종류 (Info / Ok / Ng / Warning) |
| `Controls/` | `Ui`(모양·공통), `QuadPanel`, `ChannelRunView`, `CameraView`, `ChannelResultTable`, `StatusLamp`, `CountCard`(지금 안 씀) |
| `Pages/` | `RunPage`, `CameraPage`, `RecipePage`, `SystemPage`, `RecipeSelectForm`, `PasswordForm` |
| `ThreadTest/` | 0단계 시험 프로그램 (카메라 스레드·취득 방식 시험 A~H) |

VProSTD 와 내용이 같은 파일은 README "VProSTD 와 같은 내용의 파일" 표 참고 (한쪽 버그를 고치면 다른 쪽도 맞춘다).

---

## 3. 핵심 클래스

### 3.1 MultiVisionApp

| 구성원 | 설명 |
|---|---|
| `System`, `Logger`, `Channels[4]`, `Recipe`, `RecipeName`, `FileMode`, `IsAutoRunning` | 상태 |
| `LoadRecipe(name)` | 바이트 확인 → 임시로 4개 불러오기 → 이전 레시피 닫고 교체 → 약속 확인 알림 (4.2) |
| `UnloadRecipe()` | `RecipeUnloading` 이벤트(편집 화면 연결 끊기) → Job 정리 |
| `SaveRecipe()`, `SaveRecipeAs(name)` | 불러온 채널 Job 을 `CAMn.vpp`(Minimum 저장, 이전 파일 `.bak`) + `recipe.xml`. SAVE AS 실패 시 새 폴더 정리 |
| `FindCameras()` | SEARCH |
| `ConnectChannels(indices, serials)` | 실제 카메라 채널이 있을 때만 검색 1번, 같은 시리얼 막기, 채널별 연결, 레시피 노출 적용. 작업 스레드에서 불러도 됨 |
| `ConnectSavedCameras()` | 시작 때 자동 연결 (`AutoConnect`, 사용 + 시리얼 있는 채널) |
| `DisconnectChannel`, `SaveCameraSettings`, `SetExposure` | 카메라 칸 버튼 |
| `WriteLog(text)`, `WriteLog(channel, text)` | 파일 쓰기 후 `LogAdded` 이벤트 (화면 쪽 예외는 삼킴) |
| `Shutdown()` | 편집 화면 끊기 → 채널별 `TryShutdown(2000)` (응답 없는 채널은 건너뜀) → `ReleaseCameras()` |
| 이벤트 | `LogAdded`, `RecipeChanged`, `RecipeUnloading`, `ChannelChanged`, `SystemChanged`, `RecipeSettingsChanged` |
| `Confirm`, `Warn` | 확인·알림 창 (화면이 MessageBox 로 연결) |

### 3.2 CameraChannel

| 구성원 | 설명 |
|---|---|
| `Index`(1~4), `Label`(CAMn, 파일·로그용), `DisplayName`(화면 이름) | |
| `Settings`(system.xml 채널), `Recipe`(recipe.xml 채널), `Camera`, `Job`, `Files` | |
| `IsInspected` | `Settings.Enabled && Recipe.Use` |
| `Connect`, `Disconnect`, `ApplyRecipeExposure`, `SetExposure` | 카메라 (잠금 안) |
| `GrabOnly()` | TRIGGER / LIVE 1장 |
| `StartGrab()`, `CompleteGrab(ticket)`, `NextFileImage()`, `Flush()` | AUTO 회차 취득 |
| `AcquireAndInspect(fileMode)` | RUN ONCE: 취득 → 검사 → 카운트 |
| `Inspect(image, source)`, `CountImageError(source, msg)` | AUTO: 받은 이미지 검사 / 취득 실패 기록 |
| `SwapJob`, `SetJobInputImage` | 레시피 교체, 편집 화면용 입력 이미지 |
| `TotalCount`, `OkCount`, `NgCount`, `ConsecutiveErrors` | 카운트 (ERROR 는 NG 로 셈) |
| `TryShutdown(ms)` | 잠금을 못 잡으면(응답 없음) false |

### 3.3 ICameraSource

```csharp
string CameraName, Serial, VideoFormat, AcquireMode; bool IsConnected; double? Exposure;
ICogImage Grab();                 // 1장 (실패 시 Flush 후 예외)
int StartGrab();                  // 촬영 요청, 티켓
ICogImage CompleteGrab(int t);    // 티켓 이미지 받기 (실패 시 Flush 후 예외)
void Flush();                     // 남은 요청·이미지 지우기
```

| 구현 | 설명 |
|---|---|
| `CognexCameraSource` | `CogFrameGrabbers` 에서 시리얼로 찾아 AcqFifo 를 코드로 만든다 (영상 형식, Mono8, 제한 시간, 패킷 크기). 취득 방식은 5장 |
| `FakeCameraSource` | 이미지 파일을 차례로 돌려줌. `DelayMs`, `FailEvery`, `FailFrom`, `HangFrom` 으로 지연·실패·멈춤 흉내 |

### 3.4 ICycleTrigger

```csharp
string Name; bool SupportsSingleChannel;
List<CycleImage> AcquireCycle(IList<CameraChannel> channels, bool fileMode);   // 예외 없음, 실패는 CycleImage.Error
```

- `SoftwareCycleTrigger`: File Mode 면 채널별 다음 파일. 아니면 ① 모든 채널 `StartGrab` ② 티켓으로 차례로 `CompleteGrab`. 촬영은 ①에서 같이 시작하므로 회차 취득 시간 ≈ 가장 느린 카메라.
- `HardwareCycleTrigger` (자리만): PLC 신호 1개로 4대 촬영 → 채널별 도착 이미지를 trigger number 로 같은 회차끼리 맞춤. 한 대가 빠지면 그 채널만 ERROR. `SupportsSingleChannel` 은 그때 정함.
- 선택: `RunCoordinator.CreateTrigger(SystemSettings.TriggerMode)` (지금은 항상 Software).

### 3.5 RunCoordinator

| 구성원 | 설명 |
|---|---|
| `RunAutoAsync(afterCycle)` | AUTO. 멈춘 이유를 돌려줌 ("STOP" / 연속 오류 / 응답 없음 / 시작 불가 내용) |
| `StopAuto()` | 진행 중 회차가 끝나면 멈춤 |
| `RunOnceAsync(index)` | 채널 1회. AUTO 중 / 응답 없음이면 null |
| `CheckReadyForAuto()` | 시작 전 확인 목록 (응답 없음, 레시피, 검사 대상 채널, Job, 연결 또는 이미지) |
| `SaveImagesAsync(run, bitmap)` | 이미지 저장 (작업 스레드) |
| `IsHung` | 응답 없음 뒤 true → AUTO / RUN ONCE 막음 |
| `NextSeq()` | 회차 번호 (`Interlocked`) |

### 3.6 JobRunner

- `Run(image, pixelX, pixelY, analysisToolName, displayRecordName)`: 입력 넣기 → `ToolBlock.Run()` → 판정 → 화면 Record → 결과 항목 (6장).
- `CheckContract(analysisToolName)`: `InputImage` 입력, 판정할 곳(분석 툴 또는 `Result` 출력) 확인.
- `SetInputImage(image, px, py)`: 입력이 흑백이고 이미지가 컬러면 흑백으로 바꿔 넣음. `PixelX`/`PixelY` 입력이 있으면 채널 값.
- `GetScriptErrors()`: `ToolBlock.ScriptError` 에서 '-' 로 시작하지 않는 줄.

### 3.7 ResultLogger

모든 파일 쓰기는 `_fileLock` 안에서 한다 (4채널 스레드가 동시에 부름). 실패하면 예외 대신 오류 문자열을 돌려준다 (7.4).

### 3.8 ResourceUsage

- `Text()`: `메모리 n MB (.NET n MB, 정리 n회), 핸들 n, GDI n, USER n`
- `PrivateMB()`: `GetProcessMemoryInfo` (빠름, 회차마다 불러도 됨)
- `CollectIfOver(limitMb)`: 넘으면 작업 스레드에서 `GC.Collect → WaitForPendingFinalizers → GC.Collect`. 이미 정리 중이면 건너뜀. 화면을 막지 않음.

---

## 4. 시퀀스

### 4.1 프로그램 시작

```
Program.Main: Mutex 확인 (이미 실행 중이면 안내 후 종료) → 예외 처리기 → MainForm
MainForm 생성: MultiVisionApp(system.xml 읽기, 채널 4개) + RunCoordinator, 페이지 4개, 표시등, 작업자 모드
MainForm.Shown:
  ① LastRecipe 불러오기 (화면 스레드) ← 먼저 해야 카메라 연결 때 레시피 노출이 적용됨
  ② await Task.Run(ConnectSavedCameras)  ← 4대 연결 동안 화면이 멈추지 않음, 그동안 탭 이동·종료 막음
  ③ 실패한 채널을 모아 창 하나로 알림
```

### 4.2 레시피 불러오기 (`LoadRecipe`)

```
recipe.xml 읽기 (실패 → false)
① 채널마다: CAMn.vpp 없음 → 사용 채널이면 오류 / VppInspector 바이트 확인 → ToolBlock 아니면 오류, AcqFifo·I/O 있으면 경고
   오류 있으면 → 알리고 false (이전 레시피 그대로)
   경고 있으면 → Confirm (아니요면 false)
② 임시로 모두 VppFile.Load → 하나라도 실패하면 불러온 것 정리, 이전 레시피 그대로, false
③ UnloadRecipe (RecipeUnloading → 편집 화면 끊기 → 이전 Job 정리)
   채널마다 Recipe 교체, SwapJob, 레시피 이미지 경로 복원, 노출 적용
   LastRecipe 저장
④ 약속 확인(CheckContract), 스크립트 오류 → 로그·알림 (불러온 상태는 유지)
RecipeChanged 이벤트
```

### 4.3 AUTO RUN 회차 (`RunAutoAsync`)

```
[화면 스레드]  CheckReadyForAuto → 문제 있으면 로그·이유 반환
               연속 오류 0, IsAutoRunning = true, 로그 "AUTO: 시작", "MEM: AUTO 시작"
  반복 (STOP 전까지):
    await RunCycleWithTimeoutAsync ─┐
                                    ▼
    [작업 스레드] RunCycle
        Trigger.AcquireCycle(channels)            → 채널별 이미지 또는 오류   (AcquireMs)
        채널별 InspectAndRecord (ParallelInspect 면 Task 로 동시, WaitAll 은 작업 스레드에서)
            이미지 오류 → CountImageError / 아니면 channel.Inspect
            로그 1줄 + 채널 CSV 1줄                                         (CycleMs)
    Task.WhenAny(회차, Delay(ChannelResponseTimeoutMs)) → 시간 초과면 IsHung, "응답 없음" 으로 끝
    [화면 스레드] await afterCycle(cycle)          → 표시, 결과 이미지 만들기, 저장(작업 스레드) 끝날 때까지
    ResourceUsage.CollectIfOver(MemoryCollectMB)
    연속 오류 확인 (MaxConsecutiveErrors) → 넘으면 끝
    MemoryLogMinutes 마다 "MEM: ..." + "AUTO: 회차 n, 취득 평균 ..." 로그
  끝: IsAutoRunning = false, (응답 없음이 아니면) 모든 채널 Flush
      로그 "AUTO: 정지 - 이유", 회차 시간 요약, "MEM: AUTO 정지"
```

- 화면 표시가 끝나야 다음 회차를 시작한다 → 표시 중인 Record 를 다음 `Run()` 이 바꾸지 않는다.
- 응답 없는 작업은 끊을 수 없으므로 버리고(`ObserveLater` 로 나중 결과만 로그), 이후 검사를 막는다.

### 4.4 RUN ONCE (`RunOnceAsync`)

```
AUTO 중 / IsHung / 트리거가 채널별 지원 안 함 → null
Seq 새 번호 → Task.Run(channel.AcquireAndInspect → Record(로그·CSV))
WhenAny(작업, 제한 시간) → 시간 초과면 IsHung, null
CollectIfOver → 결과 반환 → 화면이 ShowAndSaveAsync
```

다른 채널의 RUN ONCE 와 동시에 할 수 있다 (채널 잠금이 따로).

### 4.5 카메라 연결 (`ConnectChannels`)

```
실제 카메라 채널이 있으면 CogFrameGrabbers 1번 만들기 (_cameraUsed = true → 종료 때 해제)
연결된 채널의 시리얼 목록 (다시 연결하는 채널은 자기 것 뺌)
채널마다: 연결할 설정(고른 시리얼이 다르면 복사본) → 같은 시리얼이면 거부
          channel.Connect (잠금 안에서 이전 카메라 닫고 열기) → 로그 "연결 - 이름 / 형식 / 취득 방식" → 레시피 노출 적용
          ChannelChanged 이벤트
실패한 채널 오류 목록 반환
```

### 4.6 종료

```
MainForm 닫기 (EXIT, Alt+F4): AUTO / RUN ONCE / 자동 연결 중이면 막음 → 종료 확인 창 → LIVE 끄기 → app.Shutdown()
Shutdown: RecipeUnloading → 채널별 TryShutdown(2000) (못 잡으면 건너뛰고 로그)
          → ReleaseCameras: 카메라를 썼으면 모든 FrameGrabber.Disconnect(false) (한 대 실패해도 계속)
```

카메라를 해제하지 않고 끝내면 R6025 오류창이 뜨고 멈춘다 (VProSTD 에서 확인). `ReleaseCameras` 를 지우지 않는다.

---

## 5. 카메라 취득 상세

### 5.1 AcqFifo 만들기 (`CognexCameraSource.Open`)

| 항목 | 값 |
|---|---|
| 카메라 찾기 | `ChannelSettings.Serial` 과 같은 `SerialNumber`. 비어 있으면 열지 않음 |
| 영상 형식 | `VideoFormat`, 비우면 카메라의 첫 번째 |
| 픽셀 형식 | `Format8Grey` |
| 제한 시간 | `TimeoutMs` (기본 2000) |
| 패킷 크기 | `PacketSize` 가 0 이 아니면 `OwnedGigEVisionTransportParams.PacketSize` |

### 5.2 취득 방식 (0단계 시험 G·H 로 정함)

| 방식 | 동작 | 시험 PC 1장 (100Mbps) |
|---|---|---|
| **카메라 소프트웨어 트리거 (기본)** | VisionPro 트리거 모델 Auto + 카메라 `TriggerMode=On`, `TriggerSource=Software` → 1장마다 `TriggerSoftware` 명령 → `CompleteAcquire(-1)` | 227 ms |
| Manual (설정 실패 시) | `StartAcquire` / `CompleteAcquire(ticket)`. 1장마다 촬영 시작·정지 | 408 ms |

- 열 때 원래 `TriggerMode`, `TriggerSource` 를 기억하고, `Dispose`(연결 끊기·종료)에서 되돌린다 (VProSTD·QuickBuild 가 같은 카메라를 Manual 로 쓰기 때문).
- `StartGrab`: fifo 에 준비된 이미지가 있으면 `Flush`(이전 회차에 늦게 온 이미지 제거) → `TriggerSoftware` → 프로그램이 매긴 티켓 반환.
- `CompleteGrab(ticket)`: 마지막 티켓이 아니면 오류. `CompleteAcquire(-1)` 로 받음. 실패하면 `Flush`.
- Manual 방식: 받은 티켓으로만 완료 (`-1` 쓰지 않음: 이전 요청 이미지가 나올 수 있음). 다른 티켓 이미지면 오류.
- 연결 로그에 방식이 나온다: `CAMERA: 연결 - ... / 카메라 소프트웨어 트리거` (또는 `Manual`).
- 하드웨어 트리거로 넓힐 때: `TriggerSource` 를 Line 으로 바꾸고 `TriggerSoftware` 를 보내지 않으면 같은 받기 구조를 쓴다.

### 5.3 Flush 규칙

0단계 시험 E: 요청 2개 중 두 번째만 받으면 첫 요청 이미지가 남는다. 그래서 다음 때 `Flush` 한다.

- 취득 실패·시간 초과 (CompleteGrab / Grab 안에서)
- AUTO 정지 (응답 없음이 아닐 때 모든 채널)
- 노출 변경, 레시피 노출 적용
- 카메라 트리거 방식으로 바꾼 직후, 트리거 전 준비된 이미지가 있을 때

### 5.4 네트워크

시험 PC 의 카메라 랜 어댑터가 100Mbps 라서 1920×1200 Mono8 (2.3MB) 전송에 약 200ms 걸렸다 (FreeRun 201.5ms).
장비는 1Gbps 랜카드(가능하면 카메라마다 포트 1개) + Jumbo 프레임(9014) 이 전제다.

---

## 6. 판정 로직 (`JobRunner.Run`)

```
1) InputImage 에 이미지 (흑백 입력이면 컬러 → 흑백), PixelX/PixelY 입력이 있으면 채널 값
   실패 → ERROR "이미지를 입력할 수 없습니다"
2) ToolBlock.Run(), TimeMs = RunStatus.TotalTime
   RunStatus = Error → ERROR
3) 판정
   CogResultsAnalysisTool (이름 = 레시피 채널 ResultsAnalysisToolName, 비우면 처음 찾은 것) 있으면
       Decision: Accept = OK, Error = ERROR, 그 밖(Warning / Reject) = NG, 결과 없음 = ERROR
   없으면 Outputs["Result"] (bool, true = OK). 그것도 없으면 ERROR
3-1) ToolBlock 바로 안의 다른 툴 중 Reject/Error 가 있으면 NG, 메시지 "실패한 툴: ..."
     (앞 툴이 실패해도 Fixture 출력에 이전 이미지가 남아 판정 툴이 Accept 를 낼 수 있기 때문)
4) 화면 Record: LastRun Record 에서 이름(레시피 DisplayRecordName, 비우면 Locate.CogFixtureTool1.OutputImage)으로 찾음.
   없으면 입력 이미지를 보여 줌
5) 결과 항목: 분석 툴의 Input / Output 항목 이름·값·종류
   ERROR 이거나 앞 툴 실패면 값을 비움 (이전 검사 값이 남아 믿을 수 없음), 열 이름은 유지
```

카운트: ERROR 는 NG 로 센다. `ConsecutiveErrors` 는 ERROR 면 +1, OK/NG 면 0.

---

## 7. 오류 처리

### 7.1 채널 격리

| 오류 | 처리 |
|---|---|
| 취득 실패 (한 채널) | 그 채널만 ERROR, 다른 채널은 검사 |
| 검사 중 예외 | `InspectCore` 가 잡아 그 채널 ERROR |
| 트리거·검사 코드의 예상 못 한 예외 | `RunCycle` / `InspectAndRecord` 가 잡아 모든(또는 그) 채널 ERROR |
| 화면 이벤트 처리 예외 | `RaiseLogAdded` / `RaiseChannelChanged` 가 삼킴 (검사로 번지지 않게) |
| 화면 표시 예외 (afterCycle) | 로그 "AUTO: 화면 표시 오류", 검사는 계속 |

### 7.2 AUTO 정지 조건

| 조건 | 기본 | 정지 이유 문자열 |
|---|---|---|
| STOP 버튼 | | `STOP` |
| 한 채널 연속 ERROR | `MaxConsecutiveErrors = 3` (0 이면 끔) | `CAM3 연속 오류 3회 (카메라 연결 / 이미지 확인)` |
| 한 회차 시간 초과 | `ChannelResponseTimeoutMs = 10000` | `CAM4 응답 없음 (10000 ms 초과). 프로그램을 다시 시작하세요.` |

STOP 이 아닌 이유로 멈추면 RUN 탭이 알림 창을 띄운다 (응답 없음은 오류 아이콘).

### 7.3 응답 없음

ToolBlock 실행이나 카메라 호출이 돌아오지 않으면 밖에서 끊을 수 없다. 그래서:
`IsHung = true` → AUTO / RUN ONCE 막음 → 종료 때 그 채널 정리는 건너뛰고 카메라 해제는 한다 → 사용자가 프로그램을 다시 시작한다.

### 7.4 기록 실패

로그·CSV·이미지 쓰기 실패는 검사를 멈추지 않는다. 오류 문자열을 받아 경고 로그로 남긴다. 로그 파일 쓰기 실패는 화면 Log 에만 알린다.

---

## 8. 데이터 형식

### 8.1 system.xml (실행 파일 옆, 장비 설정)

| 항목 | 기본 | 설명 |
|---|---|---|
| `BasePath`, `SystemPath`, `RecipePath`, `LogPath`, `ResultPath` | 실행 파일 옆 `Data\...` | 비면 기본값으로 채우고 폴더 만듦 |
| `SaveAsJpg` | false | BMP / JPG |
| `OriginSave`, `ResultSave` | true | 원본 / 결과 화면 저장 |
| `OriginNgOnly`, `ResultNgOnly` | false | NG(ERROR 포함)일 때만 |
| `LastRecipe` | | 시작 때 불러옴 |
| `EngineerPasswordSalt`, `EngineerPasswordHash` | | 둘 다 비우면 다음에 새로 정함 |
| `Version` | 1 | 설정 형식 번호 |
| `AutoConnect` | true | 시작 때 자동 연결 |
| `MaxConsecutiveErrors` | 3 | |
| `ChannelResponseTimeoutMs` | 10000 | |
| `ParallelInspect` | true | 회차 안 4채널 검사 동시 |
| `TriggerMode` | Software | 나중 Hardware |
| `MemoryLogMinutes` | 10 | 0 = 시작·정지 때만 |
| `MemoryCollectMB` | 1500 | 0 = 끔 |
| `Channels` (4개) | | 아래 표 |

채널 (`ChannelSettings`)

| 항목 | 기본 | 설명 |
|---|---|---|
| `Index` | 1~4 | 읽을 때 다시 매김 |
| `Name` | CAMn | 화면 이름 (파일·폴더에는 CAMn) |
| `Enabled` | true | 장비에 있는지 |
| `Type` | CognexGigE | `Fake` = 시험 카메라 |
| `Serial`, `VideoFormat` | | CONNECT CAMERA SAVE 로 저장 |
| `TimeoutMs` | 2000 | 1장 제한 시간 |
| `PixelX`, `PixelY` | 1.0 | mm/pixel |
| `PacketSize` | 0 | 0 = 카메라 값 |
| `Fake` | (없음) | `ImagePath`, `DelayMs`, `FailEvery`, `FailFrom`, `HangFrom` |

[주의] `Channels` 목록을 생성자에서 미리 채우지 않는다. XmlSerializer 가 파일 내용을 뒤에 덧붙여 8개가 된다. 읽은 뒤 `EnsureChannels()` 로 정확히 4개를 맞춘다 (`recipe.xml` 도 같음).

### 8.2 레시피 폴더

```
<RecipePath>\<이름>\
  CAM1.vpp ~ CAM4.vpp     채널 Job (Minimum 저장), 이전 파일 CAMn.vpp.bak
  recipe.xml              MultiRecipeSettings
```

`recipe.xml`: `Version`, `FileMode`, `Channels` 4개 (`Index`, `Use`(true), `ExposureMs`(0 = 카메라 값 그대로), `ResultsAnalysisToolName`, `DisplayRecordName`, `ImagePath`).
레시피 목록에는 `recipe.xml` 또는 `CAMn.vpp` 가 있는 폴더만 나온다.

### 8.3 기록 파일

| 파일 | 내용 |
|---|---|
| `<LogPath>\yyyyMMdd_log.txt` | `HH:mm:ss.fff  [CAMn] 내용` (UTF-8) |
| `<LogPath>\yyyyMMdd_CAMn_result.csv` | `Time,Seq,Mode,Source,Judge,TimeMs,<결과 항목...>`. 항목이 바뀌면 머리글을 다시 씀 (ERROR 결과는 머리글을 바꾸지 않음) |
| `<ResultPath>\yyyyMMdd\CAMn\HHmmss_fff_Seq000123_NG_Origin.bmp` | 원본 |
| `..._Result.bmp` | 결과 화면 (화면 스레드에서 `CogRecordDisplay.CreateContentBitmap` 으로 만듦) |

같은 Seq 를 가진 4채널 CSV 줄이 같은 AUTO 회차다.

### 8.4 주요 로그 줄

| 줄 | 뜻 |
|---|---|
| `[CAMn] AUTO #123: NG  CAMERA  (14.7 ms)  실패한 툴: ...` | 채널 검사 1회 |
| `AUTO: 시작 (CAM1, CAM2, CAM3, CAM4, Software, 동시 검사)` | |
| `AUTO: 정지 - 이유` | |
| `AUTO: 회차 n, 취득 평균 69 ms (최대 82), 검사까지 평균 91 ms (최대 110), 화면 포함 1회차 298 ms` | 회차 시간 |
| `MEM: 회차 n - 메모리 1225 MB (.NET 17 MB, 정리 102회), 핸들 1437, GDI 169, USER 399` | 자원 |
| `[CAMn] CAMERA: 연결 - 이름 (시리얼) / 형식 / 카메라 소프트웨어 트리거` | 연결 |

---

## 9. 화면 설계

### 9.1 공통

- 탭 페이지는 칸이 4개라 디자이너 없이 코드로 만든다. `MainForm` 의 타이틀 바·탭 버튼만 디자이너.
- Core 이벤트는 어느 스레드에서나 오므로 화면은 `Ui.Post`(`BeginInvoke`)로 받는다.
- 4분할은 `QuadPanel` (CAM1 왼쪽 위, CAM2 오른쪽 위, CAM3 왼쪽 아래, CAM4 오른쪽 아래). `Zoom(n)` = n 칸만 전체, 나머지 숨김. `Zoom(0)` = 4분할.
  숨긴 Display 로도 결과 이미지가 똑같이 만들어진다 (0단계 시험 F) → 확대용 Display 를 따로 두지 않는다.
- 탭 이동·종료 막기: AUTO 중, RUN ONCE 중, 자동 연결 중.
- 작업자 모드는 RUN 탭만. 다른 탭은 엔지니어 비밀번호 (처음이면 새로 정함). 엔지니어 → 작업자로 바꾸면 RUN 탭으로.

### 9.2 RUN 탭 (`RunPage`)

| 영역 | 구성 |
|---|---|
| 칸 (`ChannelRunView`) | 제목줄: 이름 / 판정 칸(OK 초록, NG 빨강, ERROR 주황, OFF·대기 회색) / `#Seq 시간 ms T n OK n NG n 수율%` (OK 초록, NG 빨강) / RUN ONCE / ⤢. 아래 `CogRecordDisplay` |
| 결과 표 (`ChannelResultTable`) | 4분할: 최근 값 (항목 / 종류 In·Out / 값, Out 값 True/False 는 초록/빨강). 확대: 그 채널 이력 (Time / Seq / Judge / 항목들, 최신 위, 최대 500줄). 이력은 숨겨져 있어도 계속 쌓음 |
| 오른쪽 | AUTO RUN / STOP(정지 중... 표시) / COUNT RESET / MODEL LOAD, 채널별 카운트 요약 (OK 초록, NG 빨강), Log (종류별 색), LOG CLEAR |

회차 표시 (`ShowAndSaveAsync`): 채널마다 표에 추가 → 칸에 Record 표시 → 저장할 때만 결과 그림 만들기 → 저장은 작업 스레드 → 모두 끝나면 그림 정리.
RUN ONCE 버튼은 채널마다 따로 막고 푼다.

### 9.3 CONNECT CAMERA 탭 (`CameraPage`, `CameraView`)

| 칸 버튼 | 동작 |
|---|---|
| 카메라 선택 | SEARCH 결과 목록 (저장된 시리얼이 있으면 그것을 고름) |
| CONNECT | 고른 시리얼로 연결 (저장 전). 작업 스레드 |
| TRIGGER | `GrabOnly` 1장 (작업 스레드) → 화면, 그 채널 Job 입력 이미지로도 넣음 (RECIPE 편집 화면에서 바로 실행해 볼 수 있게). TRIGGER ALL 도 같음 |
| LIVE | 한 번에 한 채널만. 작업 스레드에서 계속 `GrabOnly` → 화면. 탭을 떠나면 꺼짐 |
| 노출 | 바로 적용 + 레시피 채널 노출로 기억 |
| SAVE | 시리얼·영상 형식 → system.xml, 노출 → recipe.xml (레시피를 불러온 경우) |
| IMAGE / FOLDER | File Mode 이미지 |

오른쪽: SEARCH, CONNECT ALL, TRIGGER ALL, File Mode.

### 9.4 RECIPE 탭 (`RecipePage`)

- CAM1~4 선택 → 그 채널 설정(사용 / 판정 툴 이름 / 화면 Record)과 ToolBlock 편집 화면(`CogToolBlockEditV2`, 1개).
- 오른쪽: 레시피 목록, LOAD / NEW / COPY / SAVE / SAVE AS / DELETE / IMPORT.
- **[안전] 편집 화면은 RECIPE 탭이 보일 때만 ToolBlock 에 연결한다** (`VisibleChanged`). 연결된 채로 작업 스레드가 같은 ToolBlock 을 실행하면 편집 화면이 화면 스레드를 기다려 멈춘다 (5단계 시험에서 10초 응답 없음으로 발견).
- IMPORT 대상이 지금 불러온 레시피면 가져온 뒤 다시 불러온다 (저장하지 않은 변경은 사라짐, 확인 창에 안내).

### 9.5 SYSTEM 탭 (`SystemPage`)

경로 5개, 이미지 저장(BMP/JPG, 원본·결과 각각 저장·NG 만), 자동 연결, 동시 검사, 연속 오류 정지, 응답 제한 시간, 채널 표(이름·사용·PixelX/Y·제한 ms·Packet, 시리얼·형식은 보기만), LOAD / SAVE.
`TriggerMode`, `MemoryLogMinutes`, `MemoryCollectMB`, `Fake` 는 화면에 없고 system.xml 에서 바꾼다.

---

## 10. 스레드 모델

| 작업 | 스레드 | 비고 |
|---|---|---|
| 화면, 레시피 불러오기·저장, 설정 저장 | 화면 | |
| 카메라 연결 (시작·CONNECT) | 작업 (`Task.Run` + await) | 0단계 시험: 다른 스레드에서 열어도 됨 |
| AUTO 회차 (취득·검사·CSV) | 작업 | 채널 검사는 Task 로 동시 |
| RUN ONCE, TRIGGER, LIVE 취득 | 작업 | |
| 화면 표시, 결과 그림 만들기 | 화면 | `CreateContentBitmap` 은 화면 스레드에서만 |
| 이미지 저장 | 작업 | |
| 메모리 정리 | 작업 | 겹치지 않게 |

잠금

| 잠금 | 지키는 것 |
|---|---|
| `CameraChannel._lock` (SemaphoreSlim, 채널마다) | 카메라·Job·노출·카운트 |
| `ResultLogger._fileLock` | 로그·CSV·이미지 파일 쓰기 |
| `ResourceUsage._collecting` (Interlocked) | 메모리 정리 겹침 |

0단계 시험 결과 (장비 PC, GigE 1대): AcqFifo / FrameGrabber 는 COM 객체가 아니고, 화면 스레드에서 연 카메라를 작업 스레드에서 써도 화면 스레드와 무관하다.
→ 채널 전용 스레드 없이 **Task + 채널 잠금**으로 만든다.

---

## 11. 메모리 관리

- VisionPro 이미지는 .NET 밖의 메모리를 쓴다. .NET 은 자기 메모리(수십 MB)만 보고 정리를 늦게 해서, 정리하지 않으면 이미지가 수 GB 쌓인다.
- 대책: 회차·RUN ONCE 뒤 `PrivateMB() >= MemoryCollectMB` 면 작업 스레드에서 정리.
- 이미지(`CogImage8Grey`)는 IDisposable 이지만 화면 Record·Job 이 참조하고 있어 직접 Dispose 하지 않는다.
- 결과 그림(`Bitmap`)은 저장이 끝난 뒤 바로 Dispose 한다.

30분 시험 (시험 카메라 4대, 창 없이 RUN 화면 경로, 1000회차마다 STOP/AUTO)

| | 정리 없음 | 1500MB 넘으면 정리 |
|---|---|---|
| 회차 (오류) | 5,465 (0) | 5,876 (0) |
| 1회차 평균 | 330 ms | 306 ms |
| 메모리 | 1,098 ~ 5,024 MB | 487 ~ 1,405 MB |
| GDI / USER | 141~173 / 394~403 | 139~173 / 398~401 |
| 핸들 | 1,261 → 1,524 | 1,423 ~ 1,443 |

시간 내역 (정리 있음): 취득 69 ms, 검사까지 91 ms, 화면 포함 298 ms → 화면 표시·결과 그림·저장이 약 200 ms.

---

## 12. 확장 자리

| 확장 | 자리 | 할 일 |
|---|---|---|
| PLC 하드웨어 트리거 | `ICycleTrigger`, `SystemSettings.TriggerMode`, `RunCoordinator.CreateTrigger` | `HardwareCycleTrigger` 구현 (카메라 `TriggerSource=Line`, 채널별 도착 이미지를 trigger number 로 맞춤, 빠진 채널 ERROR), RUN ONCE 지원 여부 결정 |
| 다른 카메라 종류 | `ICameraSource`, `CameraTypes`, `CameraChannel.OpenCamera` | 새 구현 (SDK 취득 → `CogImage8Grey`) |
| 4채널 전체 판정 | `CycleResult` (Seq 별 4채널 결과) | 판정 규칙, 화면 칸, CSV |
| PLC 신호 출력 | 타이틀 바 PLC 표시등 자리 | 통신 모듈 |

---

## 13. 시험 결과 요약

| 단계 | 시험 | 결과 |
|---|---|---|
| 0 | ThreadTest A~F (장비 PC, GigE 1대) | 스레드 무관, Flush 필요, 숨긴 Display 결과 그림 정상 |
| 0 | ThreadTest G·H | 노출·지연 무관, 100Mbps 가 병목, 카메라 소프트웨어 트리거가 Manual 보다 1장 약 180ms 빠름 |
| 2 | Core (PowerShell + 시험 이미지) | 레시피·IMPORT·병렬 5회차(1593 → 768ms)·실패 시 이전 레시피 유지 |
| 3·4 | RunTest (시험 카메라) | AUTO / RUN ONCE 동시 / 동시 취득 / 연속 오류 정지 / 응답 없음 / 종료 정리 |
| 5 | UiBuild (창 없이) | 페이지 만들기·확대·RUN ONCE·결과 표 |
| 6 | SoakTest 30분 | 누수 없음, 메모리 최고 1.4GB |

시험 프로그램 RunTest / UiBuild / SoakTest 는 저장소에 넣지 않았다. 방법은 [구현 가이드 6장](IMPLEMENTATION_GUIDE.md#6-시험).
