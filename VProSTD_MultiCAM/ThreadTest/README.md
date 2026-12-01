# ThreadTest - VProSTD_MultiCAM 0단계 시험

VProSTD_MultiCAM 을 만들기 전에, **카메라를 어느 스레드에서 열고 써야 하는지** 장비 PC 에서 확인하는 작은 프로그램이다.
이 결과로 MultiCAM 의 실행 구조(채널 전용 스레드 / 작업 스레드)를 정한다.

## 준비

- 장비 PC, GigE 카메라 **1대** (어느 것이든)
- **QuickBuild, VProSTD 등 카메라를 쓰는 프로그램은 모두 종료**한다 (같은 카메라를 동시에 쓰면 연결이 끊어짐)
- 빌드: `ThreadTest` 폴더에서
  `"C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" ThreadTest.csproj -p:Configuration=Debug -p:Platform=x64`
  → `bin\x64\Debug\ThreadTest.exe`

## 실행 순서

1. `ThreadTest.exe` 실행
2. **SEARCH** → 카메라 고르기
3. **전체 시험 (A→F)** 누르기 (약 40초). 중간에 화면이 3초씩 멈추는 것은 일부러 막는 것이다 (시험 C, D).
4. 끝나면 창을 닫는다 (닫을 때 카메라를 해제한다)
5. 실행 파일 옆 `ThreadTest_result_yyyyMMdd_HHmmss.txt` 내용을 전달한다 (카메라 시리얼은 기록하지 않음)

시험을 하나씩 하려면 CONNECT 후 A~F 버튼을 누른다. D 는 화면 스레드 연결을 닫고 새로 연다.

## 시험 내용

| 시험 | 내용 | 알아내는 것 |
|---|---|---|
| A | 화면 스레드에서 열고 화면 스레드에서 취득 20회 | 기준 시간 (VProSTD 방식) |
| B | 화면 스레드에서 열고 작업 스레드에서 5초 취득 | 시간이 A 와 같은지, 화면이 끊기는지 |
| C | B 와 같고, 취득 중 화면 스레드를 3초 막음 | **취득이 화면 스레드를 기다리는지 (핵심)** |
| D | 전용 스레드(MTA, STA 각각)에서 열고 취득, 화면 3초 막음 | 채널 전용 스레드 방식이 되는지 |
| E | StartAcquire 2번 → 두 번째 티켓만 완료 → Flush | 남은 요청이 있는지, Flush 로 지워지는지 |
| F | Display 를 가리거나 숨긴 상태에서 결과 이미지 만들기 | 확대 화면을 어떻게 만들지 (카메라 필요 없음) |
| G | (따로 누름) 노출·패킷 크기·지연 단계·트리거 기록 후, 노출 최소 / 지연 0 / 패킷 최대 / FreeRun 으로 바꿔 각각 5회 취득. 끝나면 원래 값으로 되돌림 | 취득 1장이 오래 걸리는 원인 |
| H | (따로 누름) H1 FreeRun + CompleteAcquire / H2 트리거 모델 Auto + 카메라 TriggerMode=On·TriggerSource=Software → TriggerSoftware 명령 → CompleteAcquire, 각각 10장. 끝나면 되돌림 | Manual 트리거(1장 약 400ms)보다 빠른 취득 방법 |

## 결과 보는 법

- **C 판정이 "무관"** → 화면 스레드에서 연 카메라를 작업 스레드에서 써도 됨 → MultiCAM 은 Task 방식으로 단순하게 가능
- **C 판정이 "의존"** → 작업 스레드 취득이 화면 스레드를 기다림 → **D 가 "무관"인 방식(MTA 또는 STA)으로 채널 전용 스레드** 사용
- B 의 평균 시간이 A 보다 크게 늘면 스레드 넘김 비용이 있다는 뜻
- E: "두 번째만 완료한 뒤 상태" 에서 준비 1 이면 첫 요청 이미지가 남는다 → 실패 시 Flush 필요 (설계 A-6 확인)
- F: "② 가림", "③ 숨김" 이 "같음" 이면 숨겨도 결과 이미지가 정상
- G: G2(그대로)보다 크게 줄어든 항목이 원인. 노출 최소에서 줄면 노출, 지연 0 이면 드라이버 설정, 패킷 최대면 네트워크(Jumbo), FreeRun 이면 매번 트리거하는 비용
  (2026-12-01 결과: 노출·지연 무관, 패킷 최대는 통신 실패 = 랜카드 Jumbo 꺼짐, G6 는 시험 코드 실수(FreeRun 은 CompleteAcquire 필요) → 시험 H)
- H: H1 이 약 25ms(40fps) 면 카메라·전송은 정상이고 Manual 의 매번 시작·정지가 원인. H2 가 수십 ms 면 MultiCAM 취득을 이 방식으로 바꾼다
  (2026-12-01 결과: H1 FreeRun 201.5ms, H2 226.6ms, Manual 408.6ms.
  H1 이 200ms 인 것은 시험 PC 의 카메라 랜 어댑터가 100Mbps 라서다 (2.3MB ÷ 100Mbps ≈ 200ms, 1Gbps 면 약 20ms).
  Manual 은 H2 보다 1장당 약 180ms 더 걸린다 → **MultiCAM 은 H2 방식(카메라 소프트웨어 트리거)으로 취득**하게 바꿈.
  장비에서는 카메라를 1Gbps 랜카드에 연결하고 Jumbo 프레임을 켠다.)

## 한계

- 카메라 1대 시험이다. 4대 동시 취득의 대역폭·병렬 효과는 MultiCAM 장비 시험에서 따로 본다.
- `/displaytest <이미지 파일>` 로 실행하면 시험 F 만 하고 끝난다 (카메라를 건드리지 않음).
