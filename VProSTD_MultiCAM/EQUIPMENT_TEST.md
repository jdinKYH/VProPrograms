# 장비 PC 시험 (카메라 4대)

VProSTD_MultiCAM 을 장비에 쓰기 전에 장비 PC 에서 차례로 확인한다. 각 항목의 결과(시간·로그 줄)를 적어 둔다.
로그는 `<Log Path>\yyyyMMdd_log.txt`, 채널 결과는 `<Log Path>\yyyyMMdd_CAMn_result.csv`.

## 0. 준비

| 항목 | 확인 |
|---|---|
| 랜카드 | 카메라는 **1Gbps** 랜카드에 연결 (가능하면 카메라마다 포트 1개). Windows `Get-NetAdapter` 의 LinkSpeed 가 1 Gbps 인지 |
| Jumbo 프레임 | 카메라용 랜카드 고급 설정에서 Jumbo Packet = 9014 |
| IP | 카메라와 랜카드 포트가 같은 대역 (Cognex GigE Vision Configurator 로 확인) |
| 케이블 | Cat5e 이상, 고정 나사 |
| 다른 프로그램 | QuickBuild, VProSTD 등 카메라를 쓰는 프로그램 종료 |
| 데이터 경로 | SYSTEM 탭 경로 5개가 VProSTD 와 다른 폴더 |
| 디스크 | 결과 폴더 드라이브 여유 공간 (흑백 BMP 원본 1장 ≈ 가로 × 세로 바이트, 예: 1920×1200 ≈ 2.3MB. × 4채널 × 회차 수) |

## 1. 카메라 연결 (CONNECT CAMERA 탭)

1. SEARCH → 칸마다 카메라 고르기 → CONNECT
2. 로그 확인: `[CAMn] CAMERA: 연결 - ... / 카메라 소프트웨어 트리거`
   - 끝이 `Manual` 이면 카메라 트리거 설정을 바꾸지 못한 것 → 동작은 하지만 느림. 카메라 모델·설정 확인
3. 칸마다 TRIGGER → 이미지 보임, 노출 바꿔 밝기 변하는지, SAVE
4. TRIGGER ALL → 4칸 모두 이미지
5. LIVE 를 켰다 끄기 (칸마다)
6. 프로그램을 다시 시작 → 저장한 카메라에 자동 연결되는지, 칸과 카메라가 바뀌지 않았는지 (시리얼로 고정)

## 2. 검사 (RECIPE, RUN 탭)

1. RECIPE: NEW → CAM1~4 에 IMPORT (각 Job) → 채널별 노출·판정 툴 이름 → SAVE
2. RUN: 칸마다 RUN ONCE → 판정·결과 표·이미지 저장 확인
3. AUTO RUN 1분 → STOP. 로그의 `AUTO: 회차 n, 취득 평균 .. ms, 검사까지 평균 .. ms, 화면 포함 1회차 .. ms` 를 적는다

| 측정 | 값 | 기대 |
|---|---|---|
| 취득 평균 (4대 동시) | | 1Gbps + Jumbo 면 수십 ms. 200ms 이상이면 랜카드 속도·Jumbo 확인 |
| 검사까지 평균 | | 취득 + 가장 느린 Job |
| 화면 포함 1회차 | | 장비 목표 사이클과 비교 |

4. SYSTEM 에서 "동시 검사" 를 끄고 같은 시험 → 빠른 쪽으로 정한다
5. 원본·결과 이미지 저장을 끄면 얼마나 빨라지는지 (저장 정책 결정용)

## 3. 오류 시험

| 시험 | 방법 | 기대 |
|---|---|---|
| 케이블 빠짐 | AUTO 중 카메라 1대 케이블을 뺀다 | 그 채널 ERROR 3회 → AUTO 정지, 다른 채널은 계속 판정. 로그에 `CAMn 연속 오류` |
| 다시 연결 | 케이블을 꽂고 CONNECT CAMERA 에서 그 칸 CONNECT → AUTO | 정상 회차 |
| 사용 안 함 | SYSTEM 채널 표에서 1대 "사용" 끔 → AUTO | 3채널만 회차, 끈 칸은 OFF |
| 종료 | AUTO 중 EXIT | 막힘. STOP 뒤 EXIT → 로그에 카메라 해제 |
| 다른 프로그램 | MultiCAM 종료 뒤 VProSTD 로 같은 카메라 연결·취득 | 정상 (MultiCAM 이 바꾼 카메라 트리거 설정을 되돌렸는지 확인) |

## 4. 장시간 시험

1. 이미지 저장 정책을 실제 운영과 같게 둔다
2. AUTO RUN 8시간 이상 (가능하면 하루)
3. 로그에서 10분마다 나오는 줄을 본다 (`MemoryLogMinutes`, system.xml, 기본 10분)
   - `MEM: 회차 n - 메모리 .. MB (.NET .. MB), 핸들 .., GDI .., USER ..`
   - `AUTO: 회차 n, 취득 평균 ..`
4. 판단
   - 메모리: `MemoryCollectMB`(기본 1500) 근처에서 오르내리는 것은 정상 (넘으면 정리함). **처음 1시간 뒤 최저값이 계속 오르면** 누수.
     정리 횟수(`정리 n회`)가 회차마다 늘 만큼 잦으면 `MemoryCollectMB` 를 올린다 (장비 PC 메모리의 1/4 정도까지)
   - 핸들·GDI·USER: 처음 몇 회차 뒤 거의 같아야 한다. 계속 늘면 누수 (GDI 10000 이 Windows 한도)
   - 취득 평균이 시간이 지나며 늘지 않는지
   - ERROR 회차 수 (CSV 의 Judge 열)
5. 끝나면 STOP → 로그 마지막 `MEM: AUTO 정지` 줄과 CSV 를 보관

## 5. 결과 정리

시험한 날짜, 프로그램 커밋, 카메라 대수·해상도, 랜카드 속도, 위 표의 값, 장시간 시험 시작·끝 MEM 줄을 WORKLOG 에 적는다.
(공개 저장소이므로 카메라 시리얼·장비·고객 이름은 적지 않는다.)
