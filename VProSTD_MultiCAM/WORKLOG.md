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

## 다음 세션 시작점

- 시험 G 결과 확인 → 취득 400ms 원인 정리
- 2단계: Core (채널 설정, 폴더 레시피, CameraChannel, JobRunner, 로그 잠금·채널별 CSV)
