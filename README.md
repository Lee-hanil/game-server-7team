# 미로 탈출 (Maze Escape) — 게임서버 프로그래밍 기말 프로젝트

22220677 이진우 · 7팀 기획 "2인 협동 미로 탈출" 을 서버·클라이언트로 구현했습니다.

- GitHub : https://github.com/Lee-hanil/game-server-7team (작업 브랜치 `final`, 기반 코드 `ticket-099` 브랜치)
- 기획서·ERD·화면 흐름 : [docs/GAME_PLAN.md](docs/GAME_PLAN.md), [docs/images/](docs/images/)
- 게임 이름 : **MazeEscape (미로 탈출)**
- 솔루션 : [MazeEscape.sln](MazeEscape.sln) — `GameServer`(서버) + `MazeClient`(콘솔 클라이언트, 중간과제 TestClient 를 고친 것)
- 이 작업에 쓴 프롬프트 기록 : [prompts.md](prompts.md)
- 플레이 영상 (28초, 한글 자막) : [docs/MazeEscape_play.mp4](docs/MazeEscape_play.mp4) — 게임 시작 → 벽 충돌 → 치팅 시연(H) → 클리어·저장까지.
  화면은 실제 서버·클라이언트 출력을 자르거나 늘리지 않고 그대로 녹화한 것이고, 키 입력은 녹화용 스크립트가 대신 눌렀습니다.
  녹화용 스크립트는 제출물에 없습니다. 직접 실행은 아래 [실행 순서](#실행-순서) 대로 하면 됩니다.

## 어떤 게임인가

**캐릭터 하나를 두 사람이 키를 나눠 같이 조종해서 미로를 빠져나가는 2인 협동 게임**입니다.

- 한 사람은 위·아래(`W`·`S`), 다른 사람은 왼쪽·오른쪽(`A`·`D`)만 맡습니다. 혼자서는 원하는 길로 갈 수 없습니다.
- 캐릭터는 한 번 출발하면 멈추지 않고 계속 나아가서, 갈림길마다 맡은 사람이 **제때** 방향을 꺾어 줘야 합니다.
- 벽에 부딪히면 둘 다 출발점부터 다시 시작합니다. 코인·보석을 모으며 빨리 빠져나갈수록 스테이지 랭킹이 올라갑니다.
- 콘솔(터미널) 게임이고, 서버 1개에 클라이언트 2개가 접속해서 합니다.

### 벤치마킹 — WASD : 토리의 모험

처음 기획부터 **[WASD : 토리의 모험](https://store.steampowered.com/app/3811390/WASD)** (EVNA Games, 2025, Steam 협동 게임)을 벤치마킹했습니다.
여러 명이 W·A·S·D 를 나눠 맡아 캐릭터 하나를 움직이고, 출발하면 멈출 수 없으며, 벽이나 장애물에 닿으면 바로 죽는 "우정파괴 협동 게임" 입니다.
(게임 설명 참고 : [나무위키](https://namu.wiki/w/WASD%20:%20%ED%86%A0%EB%A6%AC%EC%9D%98%20%EB%AA%A8%ED%97%98))

| | WASD : 토리의 모험 | MazeEscape (이 프로젝트) |
|---|---|---|
| 인원 · 키 분담 | 2~4명, 키를 랜덤으로 나눠 맡음 | 2명 고정, 방장 `W`·`S` / 들어온 사람 `A`·`D` |
| 이동 | 출발하면 멈출 수 없고 방향만 바꿈 | 같음 (스테이지마다 한 칸 이동 간격이 다름) |
| 부딪힘 | 벽·장애물에 닿으면 즉시 사망 | 둘 다 출발점에서 다시 시작, 시도 횟수 +1 |
| 코인 | 스테이지마다 필요한 코인을 모아야 함 | 코인·보석은 점수 (팀 점수로 랭킹에 반영) |
| 기록 | 사망 횟수 · 타이머 표시 | 클리어 시간 · 시도 횟수 · 점수를 DB 에 저장하고 스테이지별 랭킹 |
| 형태 | 유니티 그래픽 게임 | 콘솔 게임 + 직접 만든 서버 (판정은 모두 서버가 함) |

가져온 것은 **"키를 나눠 캐릭터 하나를 같이 조종하고, 멈출 수 없다"** 는 조작 아이디어뿐이고, 게임 이름 · 맵 3개 · 화면 · 점수 규칙 · 서버/클라이언트 코드는 모두 새로 만들었습니다.
첫 구현은 각자 캐릭터를 하나씩 움직이는 미로 게임이 되어 기획과 달랐고, 기획대로 공동 조작 방식으로 다시 바꿨습니다 ([prompts.md](prompts.md) [4]·[5]).

## 게임 규칙 (요약)

**두 사람이 캐릭터 하나를 같이 조종하는 협동 미로 탈출**입니다.

1. 닉네임 입력 (1회성, 2~12자, 접속 중 중복 불가)
2. 로비에서 **방 만들기**(스테이지 선택 → 6자리 입장 코드) 또는 **코드로 입장**. 2명이 모이면 바로 시작합니다.
3. **키 분담** : 방장은 `W`·`S`(위·아래), 들어온 사람은 `A`·`D`(왼쪽·오른쪽)만 쓸 수 있습니다. 방향키도 됩니다.
4. 아무 방향키를 누르면 출발하고, 캐릭터는 **멈추지 않고** 스테이지마다 정해진 간격(0.25초 / 0.2초 / 0.16초)으로 한 칸씩 나아갑니다. 키는 방향만 바꿉니다.
   그래서 위·아래로 꺾을 때는 방장이, 좌·우로 꺾을 때는 들어온 사람이 제때 눌러 줘야 합니다.
5. 벽 `##` 이나 장애물 `XX` 에 **부딪히면 둘 다 처음부터** (코인·점수 초기화, 시도 +1, 1초 대기)
6. 코인 `$` 10점, 보석 `<>` 50점 (점수는 `item_types` 테이블 값). 점수는 그 순간 방향을 정하고 있던 사람 몫으로 기록되고, 팀 점수는 둘의 합입니다.
7. 종점 `[]` 에 닿으면 **클리어** → 결과 화면에 이번 판 순위와 TOP 10
8. 게임 중 한 명이 나가면 판은 "중간 이탈(ABANDON)" 로 끝나고 남은 사람은 로비로 돌아갑니다.
9. **혼자 연습** (로비 `4`) : 상대 없이 바로 시작하고 혼자 `W`·`A`·`S`·`D` 를 모두 씁니다. 맵·속도·부딪힘·코인 판정은 같고,
   기록은 **랭킹·MySQL·MongoDB 어디에도 저장하지 않습니다** (판 번호도 쓰지 않음). 맵을 익히거나 혼자 테스트할 때 씁니다.

이동·부딪힘·코인·클리어 판정과 이동 속도는 **모두 서버**가 정합니다. 클라이언트는 방향 입력을 보내고 결과를 그릴 뿐입니다.
(기획서 : [docs/GAME_PLAN.md](docs/GAME_PLAN.md))

## 준비물

| 항목 | 버전 / 주소 | 없으면 |
|---|---|---|
| .NET SDK | 8 이상 (9, 10 도 됨 — `RollForward=Major`) | 빌드 불가 |
| MySQL | 8.x, **localhost:3306** | 서버는 뜨지만 기본 맵만 쓰고 결과를 저장하지 않음 |
| Redis | **127.0.0.1:6379** | 랭킹을 MySQL 로 계산 (화면에 "읽은 곳 : MySQL" 표시) |
| MongoDB | **127.0.0.1:27017** | 판 로그만 저장 안 됨 (나머지는 정상) |

> 윈도우에서 Redis 는 공식 설치본이 없으므로 Memurai, WSL 의 redis-server, 또는 Docker(`docker run -p 6379:6379 redis`) 중 하나를 쓰면 됩니다.
> MongoDB 는 MongoDB Community Server(MSI) 를 기본 설정으로 설치하면 27017 에서 돕니다.

포트 (학번으로 정해짐, [Shared/StudentConfig.cs](Shared/StudentConfig.cs)) : **TCP 13584**, **UDP 13585**

## DB

- DB 이름 : **`maze_escape_22220677`** (MySQL, MongoDB 둘 다 같은 이름)
  같은 팀원이 같은 게임을 따로 제출해 한 PC 에서 점검해도 DB·Redis 키가 겹치지 않도록 학번을 붙였습니다.
- SQL 위치 : [sql/schema.sql](sql/schema.sql) (테이블·뷰), [sql/seed.sql](sql/seed.sql) (아이템 종류 + **스테이지 3개 맵 데이터와 한 칸 이동 간격**)
- MySQL 테이블 : `stages`, `item_types`, `players`, `matches`, `match_results`, 뷰 `v_rankings`
- ERD 와 다른 점 : ERD 의 `item_pickups` 는 공지대로 **MongoDB `match_logs`** 로 옮겼습니다 (이동 궤적·방향 입력·코인 획득·사망 위치를 판 하나당 문서 하나로).
  공동 조작 규칙에 맞게 `stages.step_ms`(한 칸 이동 간격), `match_results.control_keys`(맡은 키), `match_results.turns_count`(방향 전환 횟수) 를 더했습니다.
- Redis 키 : `maze:22220677:rank:stage:{stageId}` (Sorted Set, member = matchId), `maze:22220677:match:{matchId}` (Hash, 표시용 정보)

### 접속 정보 — `GameServer/dbsettings.json`

주소는 위 표대로 localhost 로 고정이고, 계정·비밀번호만 PC 마다 다릅니다.
GitHub 에는 [GameServer/dbsettings.example.json](GameServer/dbsettings.example.json) 만 있고 실제 `dbsettings.json` 은 `.gitignore` 입니다.

- **아무것도 안 해도 됩니다.** 서버를 처음 켜면 example 을 복사해 `GameServer/dbsettings.json` 을 만들고 (`root`, 비밀번호 없음),
  MySQL 로그인이 실패하면 콘솔에서 **비밀번호를 물어본 뒤 그 파일에 저장**합니다 (최대 3번, 엔터만 누르면 DB 없이 실행).
- 직접 넣고 싶으면 `dbsettings.example.json` 을 같은 폴더에 `dbsettings.json` 으로 복사하고 `MySql.User` / `MySql.Password` 를 고치면 됩니다.
- `maze_escape_22220677` DB 가 없으면 서버가 **schema.sql → seed.sql 을 자동으로 실행**합니다. 손으로 만들려면:
  ```bash
  mysql -u root -p < sql/schema.sql
  ```
  ```bash
  mysql -u root -p maze_escape_22220677 < sql/seed.sql
  ```
  (schema.sql 은 `DROP` 후 다시 만들기 때문에 기존 기록이 지워집니다.
  예전 버전 스키마(`step_ms` 열이 없는 것)가 있으면 서버가 알아보고 다시 만듭니다.)

## 실행 순서

1. MySQL, Redis, MongoDB 를 켭니다 (없는 것은 건너뛰어도 서버는 뜹니다).
2. 압축을 푼 폴더(= `MazeEscape.sln` 이 있는 폴더)에서 서버 실행:
   ```bash
   dotnet run --project GameServer
   ```
   시작 로그에서 `[MySQL] ... 연결`, `[Redis] ...`, `[MongoDB] ...`, `[틱 루프] 33ms 간격` 을 확인합니다.
   비밀번호를 물어보면 MySQL root(또는 dbsettings.json 의 계정) 비밀번호를 입력합니다.
3. 터미널을 **두 개 더** 열고 각각 클라이언트 실행:
   ```bash
   dotnet run --project MazeClient
   ```
   다른 PC 의 서버에 붙으려면 `dotnet run --project MazeClient -- 192.168.0.10` 처럼 IP 나 컴퓨터 이름을 줍니다 (기본 127.0.0.1).
   화면은 윈도우 터미널 기본 크기(120×30)에 맞춰져 있습니다. 창이 더 작으면 아래쪽 줄이 잘립니다.
4. 클라이언트 A : 닉네임 → `1` 방 만들기 → 스테이지 번호 → 입장 코드 확인
   클라이언트 B : 닉네임 → `2` 코드로 입장 → 코드 입력 → 바로 게임 시작
5. 로비에서 `3` 을 누르면 스테이지별 랭킹 TOP 10 을 볼 수 있습니다.
   혼자 확인할 때는 클라이언트 하나만 띄우고 로비에서 `4` (혼자 연습) → 스테이지 번호를 누르면 됩니다 (저장 안 됨).
6. 서버 종료는 `Ctrl+C` (저장 큐에 남은 작업을 최대 5초 기다렸다가 끝납니다).

Visual Studio 2022 에서는 `MazeEscape.sln` 을 열고 GameServer 를 시작한 뒤, MazeClient 를 "새 인스턴스 시작" 으로 두 번 띄워도 됩니다.

### 게임 중 키

| 키 | 동작 |
|---|---|
| 내 키 (`W`·`S` 또는 `A`·`D`, 방향키도 됨) | 캐릭터 방향 바꾸기 (처음 누르면 출발). 상대 키를 누르면 "상대 담당" 안내만 나오고 보내지 않음 |
| `H` | **핵 시연** — 조작된 클라이언트처럼 **상대 키로** 방향 입력 10개를 한 번에 보냄. 서버가 남의 키·너무 빠른 입력을 거부하고 서버 콘솔에 `[치팅 의심]`, 내 화면은 서버 위치로 되돌아감. 혼자 연습에서는 상대 키가 없어 안내만 나옴 |
| `L` | **인공 지연** 0 → 100 → 200ms (UDP 왕복). 지연이 있어도 내 입력은 예측으로 바로 보임 |
| `P` | **예측 끄기/켜기** — 끄면 내가 꺾은 것이 왕복 지연만큼 늦게 보이는 것을 비교할 수 있음 |
| `I` | **보간 끄기/켜기** — 끄면 서버 위치가 칸 단위로 툭툭 끊겨 보임 |
| `Q` / `Esc` | 게임에서 나가기 (상대에게 PARTNER_LEFT) |

화면 아래 `[예측]`, `[보간]`, `[UDP]` 줄에 보낸 seq / 서버가 처리한 seq / 확인 대기 입력 / 보정 횟수 / 그리는 틱 / 늦게 와서 버린 STATE 수가 나옵니다.
예측 위치와 서버가 확인한 위치가 한 칸 이상 벌어지면 서버 위치가 `()` 로 같이 보입니다.

## 배운 내용 1~6 이 들어간 곳

### 1. TCP 길이 머리말 · async

| 내용 | 위치 |
|---|---|
| `[4바이트 길이][JSON 본문]` 프레임 만들기 | [GameServer/Network/PacketHelper.cs](GameServer/Network/PacketHelper.cs) `Frame()` (26행) |
| 길이만큼 다 읽을 때까지 반복해서 읽기 (TCP 는 경계가 없음), 본문 16KB 초과 차단 | 같은 파일 `ReceiveAsync()` (55행), `ReadExactAsync()` (70행) |
| 세션마다 `async` 수신 루프, 패킷 하나가 실패해도 연결 유지 | [GameServer/Network/ClientSession.cs](GameServer/Network/ClientSession.cs) `RunAsync()` (67행) |
| 보내기는 `Channel` 큐 + 전용 `SendLoopAsync` 하나 (동시에 두 번 보내서 섞이는 것 방지) | 같은 파일 `Send()` (105행), `SendLoopAsync()` (111행) |
| 패킷 종류 분기, 로그인 전 패킷 거부 | [GameServer/Network/PacketRouter.cs](GameServer/Network/PacketRouter.cs) |
| 클라이언트 쪽 같은 형식 수신 | [MazeClient/Net/Connection.cs](MazeClient/Net/Connection.cs) `TcpReceiveLoopAsync()` (99행), `ReadExactAsync()` (127행) |
| 패킷 정의 | [Shared/Protocol.cs](Shared/Protocol.cs) |

### 2. UDP 위치 동기화 · 보간

| 내용 | 위치 |
|---|---|
| UDP 소켓, `HELLO|id|token` 으로 주소 등록 (TCP 로그인 때 받은 토큰 확인) | [GameServer/Network/UdpServer.cs](GameServer/Network/UdpServer.cs) `HandleHello()` (134행) |
| `MOVE|id|seq|dir` (방향 입력) 받기, 등록된 주소가 아니면 버림(사칭 방지) | 같은 파일 `HandleMove()` (110행) |
| 매 틱 `STATE|tick|x,y,방향,이동중,다음칸틱,칸당틱,방향정한사람|id,ack|id,ack` 를 방의 두 사람에게 보냄 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `SendState()` (457행) |
| 클라이언트 UDP 수신, 오래된 틱 STATE 버림 | [MazeClient/Net/Connection.cs](MazeClient/Net/Connection.cs) `UdpReceiveLoopAsync()` (197행), [MazeClient/InGame.cs](MazeClient/InGame.cs) `HandleUdpGame()` (304행) |
| **서버 시계 추정** — 받은 틱과 도착 시각으로 "지금 서버 틱" 을 부드럽게 추정 | [MazeClient/Interpolation.cs](MazeClient/Interpolation.cs) `ServerClock.OnTick()` (28행), `Now()` (42행) |
| **스냅샷 보간** — 100ms 전 서버 시각의 위치를 그리고, 칸과 칸 사이를 한 칸 이동 시간에 걸쳐 선형 보간, 재시작 순간이동은 보간 안 함 | 같은 파일 `Interpolator.Add()` (85행), `Sample()` (96행) |

### 3. 서버 권위 · 틱 루프 · 치팅 방어 · 클라 예측

| 내용 | 위치 |
|---|---|
| 게임 상태를 바꾸는 스레드는 **틱 루프 하나뿐** (33ms 고정 간격, 다른 스레드는 `Post()` 로 일을 넘김) | [GameServer/Game/GameLoop.cs](GameServer/Game/GameLoop.cs) `Run()` (64행), `RunOneTick()` (96행) |
| 틱마다 방향 입력 처리 → 정해진 틱이면 한 칸 전진 → 부딪혔으면 재시작 / 종점이면 클리어 → STATE 전송 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `Tick()` (171행) |
| **이동 속도는 서버가 정함** — 클라는 방향만 보내고, 한 칸 간격(`stages.step_ms`)은 서버 틱으로 셈 | 같은 파일 `StepCharacter()` (257행), [Shared/MazeRules.cs](Shared/MazeRules.cs) `StepTicks()` (73행), `TryStep()` (98행) |
| 서버 판정 : 벽·맵 밖 → 장애물 → 코인 → 종점, 부딪히면 둘 다 재시작 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `StepCharacter()`, `Restart()` (308행) |
| **치팅 방어 1 : 남의 키 거부** — 맡은 키가 아닌 방향은 `FOREIGN_KEY` 로 거부 | 같은 파일 `ProcessInput()` (191행, 210행) |
| **치팅 방어 2 : 입력 속도 제한** — 토큰 버킷 (100ms 에 1번, 최대 3번 몰아서), 넘치면 `TOO_FAST` 로 거부 + `[치팅 의심]` 로그 | 같은 파일 215~224행, `Reject()` (240행), 상수는 [Shared/MazeRules.cs](Shared/MazeRules.cs) `INPUT_INTERVAL_MS`, `INPUT_BURST` |
| 중복·순서 뒤바뀐 seq 버림, 재시작 대기 중 입력 무시 | 같은 파일 `ProcessInput()` |
| **클라 예측 + 서버 재조정** — 마지막 서버 상태에서 ack 안 된 내 입력을 보낸 틱에 적용하고 지금 틱까지 한 칸씩 진행해서 그림. 새 STATE 가 오면 예측이 틀렸던 칸을 "보정" 으로 세고, ack 된 입력을 지운 뒤 다시 계산 | [MazeClient/Prediction.cs](MazeClient/Prediction.cs) `AddLocal()`, `OnServerState()` (65행), `Predict()` (82행), `Simulate()` (97행) |

### 4. MySQL · 판 종료 시 트랜잭션 저장 · 저장 큐

| 내용 | 위치 |
|---|---|
| 스키마 / 시드(맵 데이터) | [sql/schema.sql](sql/schema.sql), [sql/seed.sql](sql/seed.sql) |
| 시작 시 DB 없으면 자동 생성, `stages`·`item_types` 를 메모리로 로드 | [GameServer/Data/MySqlStore.cs](GameServer/Data/MySqlStore.cs) `InitAsync()` (51행), `EnsureSchemaAsync()` (137행), `LoadStagesAsync()` (201행) |
| 접속 기록 (`players` 의 joined_at / left_at) | 같은 파일 `InsertPlayerAsync()` (248행), `MarkPlayerLeftAsync()` (260행) |
| **판 종료 시 트랜잭션** — `matches` 1행 + `match_results` 2행을 한 트랜잭션으로, 실패하면 Rollback | 같은 파일 `SaveMatchAsync()` (275행, BeginTransaction 278 / Commit 313 / Rollback 317) |
| **저장 큐** — 틱 루프는 `Enqueue` 만 하고 끝, 백그라운드 작업 하나가 순서대로 저장 (실패 시 3번 재시도, 종료 시 남은 작업 비우기) | [GameServer/Data/SaveQueue.cs](GameServer/Data/SaveQueue.cs) `Enqueue()`, `RunAsync()` (64행), `SaveMatchAsync()` (115행), `FlushAsync()` (58행) |
| 판 기록을 만드는 곳 (클리어 / 중간 이탈) | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `Clear()`, `Abandon()` → `SaveQueue.Enqueue(new MatchEndedJob(...))` |

### 5. Redis Sorted Set 스테이지별 랭킹

| 내용 | 위치 |
|---|---|
| 스테이지마다 Sorted Set 하나 (`maze:22220677:rank:stage:{id}`), 점수 = 팀점수 → 짧은 시간 → 적은 시도 순으로 한 숫자에 합침 | [GameServer/Data/RedisRanking.cs](GameServer/Data/RedisRanking.cs) `Score()` (45행) |
| 클리어 저장 후 `ZADD`, `ZREVRANK` 로 이번 판 순위, `ZREVRANGE` 로 TOP 10 | 같은 파일 `AddAsync()` (88행), `RankOfAsync()` (103행), `TopAsync()` (112행) |
| 서버 시작 시 MySQL `v_rankings` 로 Redis 다시 채우기 (Redis 가 비어도 복구) | 같은 파일 `RebuildAsync()` (77행) |
| 순위를 CLEAR_RANK 로 두 사람에게 보냄, Redis 가 없으면 MySQL 로 계산 | [GameServer/Data/SaveQueue.cs](GameServer/Data/SaveQueue.cs) `SaveMatchAsync()`, `NotifyRank()` |
| 로비 랭킹 요청 (Redis → 안 되면 MySQL) | [GameServer/Game/Lobby.cs](GameServer/Game/Lobby.cs) `HandleRankingAsync()` |
| 결과 화면 순위·TOP 10, 로비 랭킹 화면 | [MazeClient/InGame.cs](MazeClient/InGame.cs) `RenderResultRank()`, [MazeClient/Program.cs](MazeClient/Program.cs) `RenderRanking()` |

### 6. MongoDB 판 로그 (이동 궤적 · 코인 획득 · 사망 위치)

| 내용 | 위치 |
|---|---|
| 판 진행 중 로그 쌓기 — 이동 궤적 (`moves`, 그 칸으로 갈 때 방향을 정한 사람 포함), 출발 (`starts`), 코인·보석 획득 (`pickups`), 부딪힌 위치·원인 (`deaths`), 방향 입력과 거부 결과 (`inputs`) | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) 269행 / 287행 / 316행 / 483행, `ProcessInput()`, 구조는 [GameServer/Data/MatchRecord.cs](GameServer/Data/MatchRecord.cs) `MatchLog` |
| 판 하나 = 문서 하나 (`match_logs`, `matchId`+`startedAt` 으로 찾아 덮어써서 재시도해도 중복 없음) 로 저장 (저장 큐에서 MySQL 다음에) | [GameServer/Data/MongoLog.cs](GameServer/Data/MongoLog.cs) `SaveAsync()` (68행) |
| 인덱스 (스테이지+종료 시각, 플레이어) | 같은 파일 `InitAsync()` (32행) |

확인 예시 (mongosh):

```js
use maze_escape_22220677
db.match_logs.find({}, { matchId: 1, status: 1, attempts: 1, pickups: 1, deaths: 1, summary: 1 }).sort({ endedAt: -1 }).limit(1)
```

## 폴더 구조

```
MazeEscape.sln
GameServer/            서버
  Network/             TCP 세션, 패킷 라우터, UDP
  Game/                틱 루프, 로비/닉네임, 방, 스테이지, 아이템
  Data/                MySQL, Redis, MongoDB, 저장 큐, DB 설정
  dbsettings.example.json
MazeClient/            콘솔 클라이언트
  Net/Connection.cs    TCP/UDP 연결
  UI/Screen.cs         깜빡임 없는 콘솔 화면 갱신
  Program.cs           로비·대기실·랭킹 화면
  InGame.cs            게임 화면·결과 화면
  Prediction.cs        클라 예측
  Interpolation.cs     서버 시계 추정 + 보간
Shared/                서버·클라 공용 (포트, 패킷, 게임 규칙 상수)
sql/                   schema.sql, seed.sql
docs/                  기획서, ERD, 화면 흐름, 플레이 영상
```
