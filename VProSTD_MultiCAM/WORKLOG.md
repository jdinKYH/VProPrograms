# VProSTD_MultiCAM 작업 기록

## 2026-11-30 설계

- 요구: GigE 4대, Job 4개 동시 실행, 호스트 AcqFifo 취득 → ToolBlock InputImage → Run. VProSTD 참조.
  CONNECT CAMERA·RUN 탭 4분할, 결과표 4분할, 로그 하나.
- 설계 검토 3회 후 확정 (README "확정한 설계"). 사용자 결정: 채널별 판정만, RUN ONCE 채널별 / AUTO 같이,
  폴더 레시피, 채널별 노출·PixelX/Y, 확대 보기, 나중에 PLC 하드웨어 트리거, 결과표는 최근 값 + 확대 시 이력.
- 확인이 필요한 가정은 0단계 시험으로 확인하기로 함.

## 2026-11-30 ~ 12-01 0단계 시험 (ThreadTest)

- `ThreadTest/` 작성 (시험 A~F). 이 PC 에서 시험 F(`/displaytest`) → 숨긴 Display 결과 이미지 정상.
- 장비 PC 결과 (GigE 1대, 1920x1200):
  - A 화면 스레드 취득 평균 405ms / B 작업 스레드 400ms, 화면 끊김 없음
  - C 화면 스레드 3초 막아도 취득 계속 (무관), D 전용 스레드 MTA·STA 모두 무관. AcqFifo 는 COM 객체 아님
  - E 두 번째 티켓만 완료 → 첫 요청 '준비 1' 남음, Flush 후 0
  - F 가림·숨김 결과 이미지 같음, 1장 약 33ms
- 결론: 채널 전용 스레드 불필요 (Task + 채널 잠금), 확대는 칸 숨김 방식, Flush 규칙 확정.
- 취득 1장 약 400ms 가 김 (스레드와 무관) → 시험 G(노출·패킷·지연·FreeRun 비교, 끝나면 되돌림) 추가. 결과 대기.

## 2026-12-01 1단계: 프로젝트 만들기

- VProSTD 소스를 복사 (bin/obj/.vs/매뉴얼 제외). namespace·AssemblyName `VProSTD_MultiCAM`, 새 ProjectGuid·AssemblyInfo Guid.
- 창 제목 "Vision Inspection - 4 CAM". 안내 문구의 "VProSTD 는" → "이 프로그램은".
- `Program.cs`: Mutex 로 한 번만 실행 (두 번째 실행은 안내 후 종료).
- `VProSTD_MultiCAM.sln` 에 ThreadTest 프로젝트 포함.
- 아직 동작은 VProSTD 와 같음 (카메라 1대). 데이터 기본 경로는 실행 파일 옆 `Data` 라 VProSTD 와 섞이지 않음.

## 2026-12-01 2단계: Core

1단계 화면(카메라 1대)이 계속 빌드되도록 새 Core 는 옆에 추가하고, 같이 쓰는 파일은 덧붙이기만 했다 (옛 메서드는 "[1단계 화면용, 5단계에서 지움]").

- `SystemSettings`: `Channels`(4개, `ChannelSettings`: 이름·사용·시리얼·영상 형식·제한 시간·PixelX/Y·PacketSize), `AutoConnect`,
  `MaxConsecutiveErrors`, `ChannelResponseTimeoutMs`, `Version`. `EnsureChannels` 로 항상 4개 (XmlSerializer 덧붙임 방지). 시험용 `LoadAt`.
- `MultiRecipe.cs`: `ChannelRecipe`(사용·노출·판정 툴·화면 Record·이미지 경로), `MultiRecipeSettings`(FileMode 1개),
  `MultiRecipeManager`(폴더 레시피 목록·이름 확인·만들기·복사·삭제(사용자 파일 있으면 폴더 유지)·**IMPORT**(VProSTD .vpp + .recipe.xml 노출·판정 툴)).
- `JobRunner`: PixelX/Y·판정 툴·화면 Record 를 인자로 받는 `Run`, `GetScriptErrors`.
- `CameraSources`: `StartGrab`/`CompleteGrab`(받은 티켓만, 다르면 오류)/`Flush`, 실패 시 Flush. 채널용 `Open(CogFrameGrabbers, ChannelSettings)`
  (검색 1번, 시리얼 필수, PacketSize).
- `CameraChannel`: 카메라+Job+설정+카운트+연속 오류. 채널 잠금(SemaphoreSlim). `AcquireAndInspect`(RUN ONCE), `Inspect`(AUTO),
  `CountImageError`, 검사 메서드는 예외를 던지지 않음.
- `MultiVisionApp`: 레시피 **모두 불러온 뒤에만 교체**(하나라도 실패하면 이전 레시피 유지), 저장·다른 이름 저장(실패 시 새 폴더 정리),
  `ConnectChannels`(검색 1번, 같은 시리얼 막기, 작업 스레드 가능), `ConnectSavedCameras`, `SaveCameraSettings`, 종료 정리(ReleaseCameras).
  로그는 `[CAMn]` 머리말. **화면 쪽 이벤트 처리에서 오류가 나도 검사로 번지지 않게** 막음 (시험 중 발견).
- `ResultLogger`: 파일 쓰기 잠금, 채널별 CSV(`yyyyMMdd_CAMn_result.csv`, Seq·Mode 열), 채널별 이미지 폴더(`CAMn`, 파일 이름에 Seq·판정).

시험 (scratch 사본 exe 를 PowerShell 에서 불러 호출, 시험 이미지 2BL/3TI, VProSTD 레시피 1120_STDJob 사본을 IMPORT. 카메라는 쓰지 않음)
- system.xml 저장·다시 읽기 2회 → 채널 4개 유지
- 빈 레시피 만들기·불러오기, IMPORT 4채널 → 노출 20ms 가져옴, 불러오기 OK
- 4채널 순차 / **병렬(Task) 5회차**: 판정이 이미지마다 같음(2BL OK, 3TI NG), 채널 간 섞임 없음. 5회차 순차 1593ms → 병렬 768ms
- 채널별 CSV 4개, 로그에 [CAMn], 카운트 정상
- 카메라 없이 카메라 모드 → 예외 없이 ERROR
- CAM3.vpp 없음 → 불러오기 실패·이전 레시피 유지 / CAM3 사용 끔 → 불러오기 성공, CAM3 Job 없음
- 깨진 vpp → 실패·이전 레시피 유지
- SAVE(.bak), SAVE AS(경로 바뀜), 삭제(사용자 파일 있으면 폴더 유지), 종료 정리

## 2026-12-01 3·4단계: 검사 진행 + 시험 카메라

- `Triggers.cs`: `ICycleTrigger`, `SoftwareCycleTrigger` (StartGrab 을 모두 보낸 뒤 티켓으로 차례로 받음, File Mode 는 채널별 다음 파일).
  `HardwareCycleTrigger` 는 자리만 (주석). `SystemSettings.TriggerMode`.
- `RunCoordinator.cs`:
  - AUTO (`RunAutoAsync`): [작업 스레드] 취득 → 채널 검사(ParallelInspect 면 동시) → 로그·CSV → [부른 스레드=화면] afterCycle(표시·이미지) → 다음 회차.
    화면 스레드는 await 만 함 (Wait 없음). 시작 전 확인(레시피·Job·연결·이미지), STOP 은 회차 끝나고, 끝나면 Flush.
  - 연속 오류 `MaxConsecutiveErrors` 회 → 정지. 한 회차가 `ChannelResponseTimeoutMs` 넘으면 "응답 없음" → 정지, 이후 AUTO/RUN ONCE 막음.
  - RUN ONCE (`RunOnceAsync`): 채널별, 서로 동시에 가능, AUTO 중 막음, 제한 시간 적용.
  - Seq: AUTO 회차·RUN ONCE 마다 새 번호. 이미지 저장 `SaveImagesAsync` (작업 스레드).
- `CameraChannel`: `NextFileImage`, `TryShutdown`(잠금 못 잡으면 건너뜀), 카메라 종류별 열기(Fake).
- `MultiVisionApp.Shutdown`: 응답 없는 채널은 기다리지 않고 카메라 해제로. `ConnectChannels`: 실제 카메라 채널이 있을 때만 검색.
- `FakeCameraSource` (4단계): system.xml 채널 `Type=Fake` + `Fake`(이미지 경로, 지연, n번째마다 실패, n번째부터 실패, n번째에서 멈춤).
- `SystemSettings`: `ParallelInspect`, `TriggerMode`, `FakeCameraOptions`.

시험 (scratch 사본 + C# 시험 프로그램, 시험 카메라만 사용, 실제 카메라 안 건드림) - 모두 통과
- A File Mode AUTO 5회차: 정지 이유 STOP, 회차마다 4채널, Seq 1씩 증가. (File Mode 회차 약 320ms - 이미지 파일 읽기가 대부분이라 동시/차례 차이 작음)
- B RUN ONCE 4채널 동시: 결과 4개, Seq 모두 다름
- C 시험 카메라(1장 400ms) 4대: 연결 전 시작 불가 4건 → 연결 후 가능. 회차 취득 480~520ms (동시 취득, 차례면 1600ms)
- D CAM2 2번째마다 실패 → ERROR 섞여도 계속, CAM3 3번째부터 실패 → 5회차에 "CAM3 연속 오류 3회" 로 정지
- E CAM4 2번째 취득에서 멈춤, 제한 3000ms → 3.2초에 "CAM4 응답 없음" 정지, 이후 RUN ONCE·AUTO 거부, 종료 정리 2.2초(CAM4 건너뜀)
- 채널 CSV 4개, 로그에 AUTO 시작/정지 이유

## 2026-12-01 5단계: 화면 (4분할)

- 옛 코드 지움: `VisionApp.cs`, 디자이너 페이지 4개, `SystemSettings.Camera/PixelX/PixelY`·`CameraSettings`, 옛 `JobRunner`·`ResultLogger`·`CameraSources` 메서드.
  `Recipe.cs` 는 IMPORT 용 VProSTD 설정 읽기만 남김. `LogKind` → `Core/LogKind.cs`.
- Core 추가: 결과 항목 종류(In/Out), `ConnectChannels(…, 고른 시리얼)`(저장 전 카메라로 연결), `CameraChannel.SetJobInputImage`,
  `RecipeSettingsChanged`, 이미지 저장 "NG 만"(`OriginNgOnly`, `ResultNgOnly`).
- 화면 (코드로 만듦): `Controls/Ui`(모양), `QuadPanel`(2x2, 확대 = 나머지 숨김), `CameraView`, `ChannelRunView`, `ChannelResultTable`(최근 값 / 이력),
  `Pages/RunPage`, `CameraPage`, `RecipePage`, `SystemPage`. `MainForm`: CAM1~4 표시등(코드), 자동 연결은 작업 스레드(await), 검사·연결 중 탭 이동·종료 막음.
- **발견·수정**: RECIPE 탭 편집 화면(CogToolBlockEditV2)이 CAM1 ToolBlock 에 붙어 있는 채로 RUN ONCE 가 작업 스레드에서 실행되면
  편집 화면이 화면 스레드로 갱신을 넘기고 기다려 멈춤 (시험에서 10초 "응답 없음"). → 편집 화면은 RECIPE 탭이 보일 때만 연결 (README 운영 규칙 6).

시험 (이 PC 에서 창을 띄우는 시험은 허용되지 않아, 창을 띄우지 않고 만들기만 시험. 시험 카메라만)
- MainForm + 4 페이지 만들기, 레시피 불러오기 → 페이지 갱신, RUN 확대/4분할 배치, RUN ONCE(File Mode) → 결과 표(최근 값 5행, 이력 1행),
  CONNECT CAMERA 갱신·확대, RECIPE 채널 선택, SYSTEM 채널 표 값 확인, 타이틀 표시등 - 모두 통과
- 3·4단계 시험(RunTest) 다시 실행 - 모두 통과

### 화면 확인 항목 (사용자, 이 PC 또는 장비 PC)

처음 실행하면 실행 파일 옆에 system.xml 이 새로 생기고 저장된 카메라가 없으므로 카메라에 자동 연결하지 않는다 (SEARCH / CONNECT 를 누르기 전에는 카메라를 건드리지 않음).
1. 창·타이틀: CAM1~4 표시등, 탭 4개, 글자 잘림
2. RECIPE: NEW 로 레시피 만들기 → LOAD → CAM1~4 선택 시 편집 화면 바뀜 → IMPORT(VProSTD .vpp) → SAVE / SAVE AS
3. CONNECT CAMERA: File Mode 켜고 칸마다 FOLDER → 첫 이미지 보임 / 칸 확대·복귀 / (장비 PC) SEARCH → 칸마다 카메라 고르기 → CONNECT → TRIGGER·LIVE·노출·SAVE, CONNECT ALL, TRIGGER ALL
4. RUN: RUN ONCE(칸마다) → 판정·시간·카운트·결과 표 / AUTO RUN → STOP / 칸 확대 → 이력 표 / COUNT RESET / MODEL LOAD / Log 색
5. SYSTEM: 채널 표 이름·사용 바꾸고 SAVE → 타이틀 표시등·칸 제목 바뀜
6. 검사 중 탭 이동·EXIT 막힘, 종료 시 카메라 해제 로그

## 2026-12-01 취득 방식 변경 (시험 G·H)

- 시험 G: 노출·지연 단계는 원인 아님, 패킷 최대는 통신 실패 (Jumbo 꺼짐)
- 시험 H 추가 (ThreadTest "H 트리거 방식 비교"): H1 FreeRun 201.5ms, H2 Auto + 카메라 소프트웨어 트리거 226.6ms, Manual 408.6ms
- 원인: 시험 PC 의 카메라 랜 어댑터가 100Mbps (2.3MB 전송 ≈ 200ms) + Manual 은 1장마다 시작·정지
- `CognexCameraSource`: 열 때 트리거 모델 Auto + 카메라 `TriggerMode=On`, `TriggerSource=Software` 로 바꿈 (실패하면 되돌리고 Manual).
  `StartGrab` = 남은 이미지 있으면 Flush → `TriggerSoftware`, `CompleteGrab` = 마지막 티켓만 `CompleteAcquire(-1)`.
  `Dispose` 에서 원래 카메라 설정·Manual 로 되돌림. `ICameraSource.AcquireMode` 추가 (연결 로그에 표시)
- 3·4단계 시험(RunTest, 시험 카메라) 다시 실행 - 모두 통과. **실제 카메라로는 아직 확인 안 함**

## 2026-12-01 6단계: 장시간 시험, 메모리·시간 로그, 장비 시험 순서

- `Core/ResourceUsage.cs`: 메모리·.NET 메모리·핸들·GDI·USER 를 로그 한 줄로. AUTO 시작·정지·`MemoryLogMinutes`(기본 10분)마다 `MEM:` 줄
- AUTO 정지·10분마다 `AUTO: 회차 n, 취득 평균 / 검사까지 평균 / 화면 포함 1회차` 시간
- 메모리 정리 `MemoryCollectMB`(기본 1500, 0 = 끔): AUTO 회차·RUN ONCE 뒤 메모리가 넘으면 작업 스레드에서 GC (겹치지 않게, 화면을 막지 않음)
- `EQUIPMENT_TEST.md`: 장비 PC 카메라 4대 시험 순서 (준비, 연결, 시간 측정, 오류, 장시간 판단 기준)
- 장시간 시험 (이 PC, 창 없이 MainForm 을 만들어 RUN 화면 표시·결과 이미지·저장(JPG) 경로 그대로, 시험 카메라 4대 30ms, 1000 회차마다 STOP/AUTO, 30분):

| | 정리 없음 | 1500MB 넘으면 정리 |
|---|---|---|
| 회차 (오류) | 5,465 (0) | 5,876 (0) |
| 1회차 평균 | 330 ms | 306 ms |
| 메모리 | 1,098 ~ 5,024 MB | 487 ~ 1,405 MB (정리 102회, 약 58회차마다) |
| GDI / USER | 141~173 / 394~403 | 139~173 / 398~401 |
| 핸들 | 1,261 → 1,524 | 1,423 ~ 1,443 |

  - 누수 없음 (메모리 최저값·GDI·USER·핸들이 늘지 않음). 정리 없으면 VisionPro 이미지(.NET 밖 메모리)가 수 GB 쌓임 → 정리 넣음
  - 시간 내역 (마지막 876 회차): 취득 69 ms, 검사까지 91 ms, 화면 포함 298 ms → **화면 표시·결과 이미지 만들기·저장이 약 200 ms** (화면 스레드).
    장비에서 사이클이 부족하면 결과 이미지 "NG 만 저장" 부터 켠다
  - 시험 프로그램은 scratchpad (저장소에 넣지 않음): MainForm 의 runPage.ShowAndSaveAsync 를 리플렉션으로 부름

## 2026-12-01 문서·매뉴얼

- RUN 탭: OK 는 초록, NG 는 빨강 (검사 합계, 카메라 칸 제목줄) - 7a48235
- `docs/PRD.md`(제품 요구사항), `docs/DESIGN.md`(상세설계서), `docs/IMPLEMENTATION_GUIDE.md`(구현 가이드): 7a48235 코드 기준
- 매뉴얼 `메뉴얼/`: 사용자(작업자)용·엔지니어용을 나눔. `.md` 원본 → `.html`, `.docx` (VProSTD 매뉴얼 도구 복사, docx 제목·머리글은 문서 첫 제목)
  - docx 목차는 Word 로 열어 "목차 업데이트" 후 저장해야 쪽 번호가 채워짐 (이 PC 의 자동 작업에서는 Word 저장이 막혀 하지 못함)
  - 그림은 `[그림 x-x]` 자리만 (공개 저장소라 제품 이미지가 보이는 캡처는 넣지 않음)

## 다음 세션 시작점

- 화면 확인 결과 반영 (위 항목)
- 장비 PC 시험 (`EQUIPMENT_TEST.md`) 결과 반영
- 실제 카메라로 취득 확인: CONNECT 로그에 "카메라 소프트웨어 트리거", TRIGGER·LIVE·RUN ONCE 시간, 끊은 뒤 VProSTD 로 같은 카메라 정상 취득
- 장비 PC 장시간 시험(8시간 이상) 결과로 `MemoryCollectMB` 값 정하기
