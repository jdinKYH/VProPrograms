# VProSTD_MultiCAM 구현 가이드

이 프로그램을 고치거나 넓히는 개발자를 위한 안내다. 무엇을 왜 그렇게 만들었는지는 [상세설계서](DESIGN.md), 무엇을 만드는지는 [PRD](PRD.md) 를 본다.

| 항목 | 내용 |
|---|---|
| 기준 | 2026-12-01, `vpromulticam` 브랜치 커밋 7a48235 |

---

## 1. 개발 환경

| 항목 | 내용 |
|---|---|
| OS | Windows 10/11 x64 |
| IDE | Visual Studio 2022 (MSBuild) |
| 대상 | .NET Framework 4.7.2, **x64 만**, C# 7.3 |
| 비전 | Cognex VisionPro (참조: `C:\Program Files\Cognex\VisionPro\ReferencedAssemblies\`) |
| 화면 | WinForms |

## 2. 빌드

```
cd VProSTD_MultiCAM
"C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" VProSTD_MultiCAM.csproj -p:Configuration=Debug -p:Platform=x64
```

- 결과: `bin\x64\Debug\VProSTD_MultiCAM.exe`
- `VProSTD_MultiCAM.sln` 에는 시험 프로그램 `ThreadTest` 도 있다 (빌드 방법은 `ThreadTest\README.md`).
- 프로그램이 실행 중이면 exe 를 덮어쓸 수 없어 빌드가 실패한다. **카메라가 연결된 상태일 수 있으므로 강제로 끝내지 말고** 프로그램에서 EXIT 로 끝낸 뒤 빌드한다.

## 3. 실행과 처음 설정

1. 실행 파일 옆에 `Resources\logo.png` 가 있으면 로고로 보인다 (없으면 글자).
2. 처음 실행하면 실행 파일 옆에 `system.xml` 과 `Data\` (System / Recipe / Log / Result) 가 생긴다.
   저장된 카메라가 없으므로 카메라를 건드리지 않는다.
3. RUN 외 탭을 처음 누르면 엔지니어 비밀번호를 새로 정한다.
4. 카메라 연결, 레시피 작성은 [PRD 4.1](PRD.md#41-처음-설치-엔지니어) 순서. 장비 PC 시험은 [`EQUIPMENT_TEST.md`](../EQUIPMENT_TEST.md).

---

## 4. 코드 규칙 (반드시 지킬 것)

### 4.1 스레드

| 규칙 | 이유 |
|---|---|
| 화면 스레드에서 `Task.Wait()`, `.Result` 를 쓰지 않는다. `await` 만 쓴다 | 작업이 화면 스레드로 넘기는 일을 기다리면 서로 기다려 멈춘다 |
| 작업 스레드 코드는 예외를 밖으로 던지지 않는다. 오류는 `InspectionResult.IsError` / 오류 목록 / 오류 문자열로 돌려준다 | 작업 스레드의 처리되지 않은 예외는 프로그램을 끝낸다 |
| Core 이벤트(`LogAdded`, `ChannelChanged` 등)는 어느 스레드에서나 온다. 화면은 `Ui.Post(control, ...)` (BeginInvoke) 로 받는다 | 다른 스레드에서 컨트롤을 만지면 안 된다 |
| Core 가 이벤트를 부를 때는 화면 쪽 예외를 잡는다 (`RaiseLogAdded` 처럼) | 화면 오류가 검사로 번지지 않게 |
| `CogRecordDisplay.CreateContentBitmap` 등 화면 컨트롤은 화면 스레드에서만 | |
| 오래 걸리는 일(카메라 연결·취득, 검사, 파일 저장)은 `Task.Run` + `await` | 화면이 멈추지 않게 |

### 4.2 채널·카메라·Job

| 규칙 | 이유 |
|---|---|
| 카메라·Job·노출·카운트는 **`CameraChannel` 메서드로만** 다룬다 (안에서 채널 잠금) | RUN 작업 스레드, LIVE, 편집 화면이 같은 채널을 동시에 쓰지 않게 |
| 채널 잠금 안에서 다른 채널 잠금이나 화면을 기다리지 않는다 | 교착 |
| 취득이 실패하거나 STOP·노출 변경 뒤에는 `Flush` | 남은 요청 이미지가 다음 회차에 섞인다 (시험 E) |
| Manual 방식에서는 받은 티켓으로만 `CompleteAcquire` (`-1` 쓰지 않음) | 이전 요청 이미지가 나올 수 있다 |
| **RECIPE 탭 편집 화면은 탭이 보일 때만 `Subject` 연결** | 연결된 채로 작업 스레드가 ToolBlock 을 실행하면 멈춤 (5단계에서 발견) |
| Job 을 Dispose 하기 전에 편집 화면 연결을 끊는다 (`RecipeUnloading`) | 끊긴 ToolBlock 을 편집 화면이 그리다 오류 |
| `MultiVisionApp.ReleaseCameras` 를 지우지 않는다. 종료 단계는 오류를 무시하고 끝까지 간다 | 카메라를 해제하지 않고 끝내면 R6025 오류창 |
| 카메라 시리얼이 없으면 열지 않는다 (첫 번째 카메라로 대신하지 않음) | 채널과 카메라가 바뀌는 사고 방지 |

### 4.3 설정·파일

| 규칙 | 이유 |
|---|---|
| XmlSerializer 로 읽는 클래스의 목록(`Channels`)을 생성자에서 미리 채우지 않는다. 읽은 뒤 `EnsureChannels()` | 파일 내용이 뒤에 덧붙어 8개가 된다 |
| 새 설정 항목은 기본값을 필드에 둔다 (옛 파일에 없으면 기본값) | 옛 system.xml 과 호환 |
| 레시피 교체는 "모두 불러온 뒤 교체" 를 지킨다 | 실패 시 이전 레시피 유지 |
| `.vpp` 는 불러오기 전에 `VppInspector` 로 바이트 확인 | `.vpp` 는 스크립트(코드)를 포함할 수 있다 |
| 기록(로그·CSV·이미지) 실패는 검사를 멈추지 않는다 | 디스크 문제로 장비가 서지 않게 |
| 파일 쓰기는 `ResultLogger` 의 잠금 안에서 | 4채널이 동시에 쓴다 |

### 4.4 보안 (공개 저장소)

- 비밀번호, 카메라 시리얼, 장비·고객 이름, 내부 경로를 코드·문서·커밋에 넣지 않는다.
- 엔지니어 비밀번호는 Salt + Hash 만 system.xml 에 저장한다 (`EngineerPassword`).
- 화면 캡처(png)는 커밋하지 않는다.

### 4.5 모양

- 쉬운 C# 7.3: `var` 보다 형식 이름, LINQ 보다 `foreach`, 짧은 메서드.
- 주석은 한국어. 꼭 지켜야 하는 것은 `[안전]`, 형식 주의는 `[주의]` 로 시작.
- 색은 `Theme` 에서 가져온다 (OK = `Theme.OkText`/`OkFill`, NG = `Theme.NgText`/`NgFill`).
- 탭 페이지·칸은 코드로 만든다 (디자이너 없음). `MainForm` 타이틀 바·탭 버튼만 디자이너.

---

## 5. Job(.vpp) 작성 규칙

| 항목 | 규칙 |
|---|---|
| 형식 | `CogToolBlock` 을 저장한 `.vpp` (QuickBuild Job 전체가 아님) |
| 입력 | `InputImage` (ICogImage) **필수**. 흑백 입력이면 컬러 이미지를 흑백으로 바꿔 넣어 준다 |
| 입력 (선택) | `PixelX`, `PixelY` (double) 가 있으면 SYSTEM 채널 값을 넣어 준다 |
| 판정 | `CogResultsAnalysisTool` (Accept = OK, Reject/Warning = NG, Error = ERROR). 여러 개면 레시피 채널 "판정 툴" 에 이름을 적는다 |
| 판정 (옛 방식) | 분석 툴이 없으면 Outputs `Result` (bool, true = OK) |
| 앞 툴 실패 | ToolBlock 바로 안의 툴이 Reject/Error 면 판정 툴 결과와 상관없이 NG |
| 화면 | 결과 이미지 Record 이름 기본 `Locate.CogFixtureTool1.OutputImage`. 다르면 레시피 채널 "화면 Record" 에 적는다. 못 찾으면 입력 이미지 |
| 결과 표 | 분석 툴의 Input / Output 항목이 그대로 결과 표·CSV 열이 된다. 기준을 넘었는지 보이려면 Output 식(예: `WIDTH_OK`)을 만든다 (True/False 는 초록/빨강) |
| 넣지 말 것 | ToolBlock 안의 `CogAcqFifoTool`, I/O 설정 (불러올 때 경고). 카메라는 프로그램이 연결한다 |

NEW 로 만든 빈 Job 은 `InputImage` 입력과 `Result` 출력만 있다 (그대로면 항상 NG).

---

## 6. 시험

### 6.1 File Mode (카메라 없이)

CONNECT CAMERA 탭에서 File Mode 를 켜고 칸마다 IMAGE(파일) 또는 FOLDER(폴더). 4채널 모두 같은 모드다.
레시피를 SAVE 하면 채널별 이미지 경로가 `recipe.xml` 에 기억된다.

### 6.2 시험 카메라 (Fake)

카메라 경로(StartGrab / CompleteGrab, 동시 취득, 오류)를 카메라 없이 시험한다. `system.xml` 채널에:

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

시험 카메라만 쓰면 카메라 검색을 하지 않는다 (실제 카메라 드라이버를 건드리지 않음). **장비에서는 쓰지 않는다.**

### 6.3 Core 시험 프로그램 (창 없이)

Core 는 화면 코드가 없어서 작은 C# 프로그램으로 직접 부를 수 있다. 지금까지 쓴 방법:

1. 빌드한 exe 를 **시험용 폴더로 복사**한다 (실행 중 빌드와 충돌하지 않게, 사용자 데이터를 건드리지 않게).
2. 시험 프로그램을 `csc` 로 컴파일한다 (C# 5 문법):

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe -platform:x64 -out:RunTest.exe ^
  -r:VProSTD_MultiCAM.exe ^
  -r:"C:\Program Files\Cognex\VisionPro\ReferencedAssemblies\Cognex.VisionPro.Core.dll" ^
  -r:"C:\Program Files\Cognex\VisionPro\ReferencedAssemblies\Cognex.VisionPro.dll" ^
  -r:System.Drawing.dll -r:System.Core.dll RunTest.cs
```

3. 시험 코드에서는 `SystemSettings.LoadAt(시험 폴더\system.xml)` 로 경로를 시험 폴더로 돌리고, 채널을 Fake 로 바꾸고,
   `MultiRecipeManager.Import(...)` 로 시험용 레시피(**사용자 원본이 아닌 사본** .vpp)를 만든 뒤 `MultiVisionApp` + `RunCoordinator` 를 부른다.
4. 콘솔 프로그램에서 `RunAutoAsync(...).Result` 처럼 기다려도 된다 (화면 스레드가 아님).
   화면 컨트롤을 만든 STA 스레드에서 기다리려면 먼저 `SynchronizationContext.SetSynchronizationContext(null)`.

지금까지 확인한 시험 항목 (모두 통과): File Mode AUTO 동시/차례, RUN ONCE 4채널 동시, 시험 카메라 동시 취득, 연속 오류 정지,
응답 없음 정지·이후 거부·종료 정리, 채널 CSV·로그. 자세한 결과는 `WORKLOG.md`.

### 6.4 화면 경로 시험 (창 없이)

`MainForm` 을 만들고(띄우지 않음) 컨트롤 핸들을 만든 뒤, 숨은 메시지 루프(`Application.Run(new ApplicationContext())`)에서
RunPage 의 표시·저장 경로(`ShowAndSaveAsync`, 비공개라 리플렉션)로 AUTO 를 돌린다. 장시간 메모리 시험(6단계)이 이 방법이다.
특정 컨트롤만 그림으로 확인할 때는 `Control.DrawToBitmap`.

### 6.5 실제 카메라

- 카메라 1대 스레드·취득 방식: `ThreadTest` (A~H). 결과 파일에는 시리얼을 쓰지 않는다.
- 카메라 4대·장시간: [`EQUIPMENT_TEST.md`](../EQUIPMENT_TEST.md).
- 시험 전 QuickBuild, VProSTD 등 같은 카메라를 쓰는 프로그램을 끝낸다.

### 6.6 사용자 화면 확인

`WORKLOG.md` "화면 확인 항목" 6개 (창·타이틀, RECIPE, CONNECT CAMERA, RUN, SYSTEM, 종료).

---

## 7. 자주 하는 변경

### 7.1 system.xml 설정 항목 추가

1. `SystemSettings` (공통) 또는 `ChannelSettings` (채널)에 **기본값이 있는 public 필드**를 추가한다.
2. 화면에서 바꿔야 하면 `SystemPage` 에 입력칸을 만들고 불러오기(`ShowSettings`)·저장 쪽에 한 줄씩 넣는다.
3. 읽는 쪽 코드에서 0 / 빈 값일 때의 동작을 정한다 (예: `MemoryCollectMB = 0` 이면 끔).
4. 형식이 바뀌어 옛 파일과 뜻이 달라지면 `Version` 을 올리고 읽을 때 바꿔 준다.

### 7.2 레시피 채널 항목 추가

1. `ChannelRecipe` 에 기본값 필드 추가.
2. RECIPE 탭 채널 설정 영역에 입력칸, 바뀌면 `app.NotifyRecipeSettingsChanged()`.
3. SAVE 때 `recipe.xml` 에 저장된다 (`MultiRecipeManager.SaveSettings`).
4. IMPORT 에서 VProSTD 설정으로 채울 값이면 `MultiRecipeManager.Import` 에 추가.

### 7.3 새 카메라 종류

1. `CameraTypes` 에 이름 추가.
2. `ICameraSource` 구현: `Grab` / `StartGrab` / `CompleteGrab` / `Flush`, 실패하면 Flush 후 예외, 이미지는 `ICogImage`(흑백은 `CogImage8Grey`).
3. `CameraChannel.OpenCamera` 에 분기 추가. 카메라 검색이 필요 없으면 `ConnectChannels` 의 검색 조건(`IsFake`)도 손본다.
4. 종료 시 해제가 필요하면 `MultiVisionApp.Shutdown` 에 추가 (오류를 무시하고 끝까지).
5. 시험 카메라로 RunTest 를 다시 돌리고, 실제 장비로 연결·취득·종료를 확인한다.

### 7.4 PLC 하드웨어 트리거

1. `HardwareCycleTrigger : ICycleTrigger` 를 만든다.
   - 카메라: `TriggerSource` 를 Line 으로 (`CognexCameraSource.TryUseCameraTrigger` 참고), `TriggerSoftware` 를 보내지 않음.
   - `AcquireCycle`: 채널마다 `CompleteAcquire` 로 기다리고, trigger number 로 같은 회차끼리 맞춘다. 한 대가 빠지면 그 채널만 ERROR (CycleImage.Error).
   - 제한 시간: 신호가 안 오는 것은 오류가 아니라 대기일 수 있다. 대기와 응답 없음을 나눌 규칙을 정한다.
2. `RunCoordinator.CreateTrigger` 에서 `TriggerMode == Hardware` 면 만든다.
3. `SupportsSingleChannel` 을 정한다 (false 면 RUN ONCE 가 막히고 로그가 남음).
4. SYSTEM 탭에 트리거 방식 선택을 넣고, 바꾸면 카메라를 다시 연결하게 한다.
5. 움직이는 제품이면 노출을 짧게, 스트로브·트리거 지연은 카메라 설정으로.

### 7.5 4채널 전체 판정

1. `CycleResult` 에 전체 판정을 계산하는 규칙을 추가한다 (예: 검사 대상 채널이 모두 OK 면 OK, ERROR 처리 방법을 정함).
2. RUN 탭에 전체 판정 칸, 전체 카운트.
3. 전체 결과 CSV (Seq 1줄) 를 `ResultLogger` 에 추가.
4. RUN ONCE 는 채널별이므로 전체 판정에 넣지 않는다.

### 7.6 RUN 칸 제목줄·카운트에 색 넣기

`Label` 은 한 색만 그린다. 부분 색이 필요하면 `Text` 를 비우고 `Paint` 에서 조각마다 `TextRenderer.DrawText` 로 그린다.

- 고정폭 글꼴(카운트 요약, Consolas): 글자 수 × 글자 폭으로 위치 (`RunPage.lblSummary_Paint`).
- 비례 글꼴(칸 제목줄): 조각마다 `TextRenderer.MeasureText` 로 폭을 재서 다음 위치. 띄어쓰기는 조각 앞에 둔다 (끝 띄어쓰기는 폭에서 빠질 수 있음) (`ChannelRunView.lblInfo_Paint`).
- 값이 바뀌면 `Invalidate()`.

### 7.7 로그 줄 추가

- 채널 일이면 `app.WriteLog(index, "분류: 내용", kind)` → `[CAMn]` 이 붙는다.
- 분류 머리말을 지킨다: `AUTO:`, `RUN ONCE:`, `CAMERA:`, `RECIPE:`, `SYSTEM:`, `MEM:`.
- OK/NG 결과는 `LogKind.Ok` / `LogKind.Ng`, 주의는 `LogKind.Warning` (화면 색).
- 공개 저장소이므로 시리얼은 화면 로그에만 나오게 두고 시험 결과 파일·문서에 옮기지 않는다.

### 7.8 VProSTD 와 같은 파일을 고칠 때

README "VProSTD 와 같은 내용의 파일" 표의 파일은 한쪽 버그를 고치면 다른 쪽도 맞춘다 (`VppFile`, `VppInspector`, `EngineerPassword`, `ImageSources`, `StatusLamp`, `Theme`, `PasswordForm` 등).

---

## 8. 문제 해결

| 증상 | 확인 | 조치 |
|---|---|---|
| 취득이 1장 200ms 이상 | `Get-NetAdapter` LinkSpeed, 로그 `AUTO: 회차 ... 취득 평균` | 1Gbps 랜카드, Jumbo 9014, 카메라마다 포트 |
| 연결 로그 끝이 `Manual` | 카메라가 `TriggerMode`/`TriggerSource` 설정을 지원하는지 | 동작은 하지만 느림. 카메라 설정·모델 확인 |
| 패킷 크기를 키우면 연결·취득 실패 | 랜카드 Jumbo 설정 | Jumbo 를 켜거나 `PacketSize = 0` |
| `CAMn 연속 오류 3회` 로 AUTO 정지 | 그 채널 로그의 ERROR 내용 | 케이블·전원·시리얼, File Mode 이미지 경로 |
| `응답 없음` | 어느 채널(로그), Job 스크립트 무한 반복, 카메라 끊김 | 프로그램을 다시 시작. 반복되면 Job·카메라 점검, `ChannelResponseTimeoutMs` 확인 |
| 모든 회차 NG, 결과 표 비어 있음 | 레시피 불러오기 때 "검사에 필요한 항목이 없습니다" 경고 | Job 에 `InputImage`, 판정 툴. 레시피 채널 판정 툴 이름 |
| 화면에 입력 이미지만 보임 (그래픽 없음) | 레시피 채널 "화면 Record" | 결과 이미지 Record 이름 적기 |
| 레시피 불러오기 실패, 이전 레시피 그대로 | 로그 `RECIPE:` 줄 | 빠진 `CAMn.vpp` (쓰지 않는 채널은 사용 끄기), 깨진 파일, ToolBlock 이 아닌 파일 |
| AcqFifo / I/O 경고 | | QuickBuild 에서 ToolBlock 안 AcqFifo 를 지우고 다시 저장 |
| RECIPE 탭에서 화면이 멈춤 | 편집 화면 `Subject` 규칙을 바꿨는지 | 4.2 규칙대로 되돌림 |
| 메모리가 계속 늘어남 | `MEM:` 줄의 최저값, GDI | GDI 가 늘면 Bitmap Dispose 확인. 최저값만 늘면 Job·이미지 참조 확인. `MemoryCollectMB` |
| 종료 때 R6025 | `ReleaseCameras` 실행 로그 | 해제 코드 복구 |
| 두 번째 실행이 안 됨 | 이미 실행 중 (Mutex) | 기존 창 사용 |
| VProSTD 에서 카메라가 안 찍힘 | MultiCAM 이 비정상 종료해 카메라 트리거 설정이 남았는지 | 카메라 전원을 다시 켜거나 MultiCAM 을 정상 실행·종료 |
| 엔지니어 비밀번호를 잊음 | | 프로그램을 끄고 system.xml 의 `EngineerPasswordSalt`, `EngineerPasswordHash` 를 비움 |

---

## 9. 배포 체크리스트

1. Release 또는 Debug x64 빌드, `bin\x64\<구성>\` 전체 복사 (`Resources\logo.png` 포함).
2. 장비 PC 에 같은 버전의 VisionPro 와 라이선스.
3. 장비 PC 랜카드: 1Gbps, Jumbo 9014, 카메라 IP 대역.
4. 처음 실행 → 엔지니어 비밀번호 → SYSTEM 경로(VProSTD 와 다른 폴더) → 카메라 연결·SAVE → 레시피.
5. `system.xml` 의 `Fake` 가 없는지, `Type` 이 `CognexGigE` 인지.
6. [`EQUIPMENT_TEST.md`](../EQUIPMENT_TEST.md) 순서대로 시험하고 결과를 `WORKLOG.md` 에 기록.
7. 장시간 시험 결과로 `MemoryCollectMB` 를 정한다 (장비 PC 메모리의 1/4 정도까지).

---

## 10. 저장소 규칙

| 항목 | 규칙 |
|---|---|
| 브랜치 | `vpromulticam` |
| 커밋 범위 | `VProSTD_MultiCAM/` 폴더만 (저장소 루트 README, 화면 캡처, 다른 프로젝트는 넣지 않음) |
| 커밋 메시지 | 한국어, `VProSTD_MultiCAM: 내용` |
| 기록 | 단계·시험 결과는 `WORKLOG.md`, 상태·규칙은 `README.md` |
| 공개 | 공개 저장소 → 4.4 보안 규칙 |
