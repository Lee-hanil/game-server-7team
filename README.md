# 미로 탈출 (Maze Escape) — 게임서버 프로그래밍 기말 프로젝트

22220677 이진우 · 7팀 기획 "2인 협동 미로 탈출" 을 서버·클라이언트로 구현했습니다.

- GitHub : https://github.com/Lee-hanil/game-server-7team (작업 브랜치 `final`, 기반 코드 `ticket-099` 브랜치)
- 기획서·ERD·화면 흐름 : [docs/GAME_PLAN.md](docs/GAME_PLAN.md), [docs/images/](docs/images/)
- 솔루션 : [MazeEscape.sln](MazeEscape.sln) — `GameServer`(서버) + `MazeClient`(콘솔 클라이언트, 중간과제 TestClient 를 고친 것)
- 이 작업에 쓴 프롬프트 기록 : [prompts.md](prompts.md)

## 게임 규칙 (요약)

1. 닉네임 입력 (1회성, 2~12자, 접속 중 중복 불가)
2. 로비에서 **방 만들기**(스테이지 선택 → 6자리 입장 코드) 또는 **코드로 입장**
3. 2명이 모이면 바로 시작. 두 사람은 서로 다른 출발점에서 시작합니다.
4. `W A S D`(또는 방향키)로 한 칸씩 이동. 벽은 못 지나갑니다.
5. 장애물 `XX` 에 한 명이라도 닿으면 **둘 다** 새 출발점에서 다시 시작 (코인·점수 초기화, 시도 +1, 1초 대기)
6. 코인 `$` 10점, 보석 `<>` 50점 (점수는 `item_types` 테이블 값)
7. 먼저 종점 `[]` 에 도착한 사람은 기다리고, **둘 다 도착하면 클리어** → 결과 화면에 이번 판 순위와 TOP 10
8. 게임 중 한 명이 나가면 판은 "중간 이탈(ABANDON)" 로 끝나고 남은 사람은 로비로 돌아갑니다.

이동·충돌·코인·사망·도착·클리어 판정은 **모두 서버**가 합니다. 클라이언트는 입력을 보내고 결과를 그릴 뿐입니다.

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

- DB 이름 : **`maze_escape`** (MySQL, MongoDB 둘 다 같은 이름)
- SQL 위치 : [sql/schema.sql](sql/schema.sql) (테이블·뷰), [sql/seed.sql](sql/seed.sql) (아이템 종류 + **스테이지 3개 맵 데이터**)
- MySQL 테이블 : `stages`, `item_types`, `players`, `matches`, `match_results`, 뷰 `v_rankings`
- ERD 와 다른 점 : ERD 의 `item_pickups` 는 공지대로 **MongoDB `match_logs`** 로 옮겼습니다 (이동 궤적·코인 획득·사망 위치를 판 하나당 문서 하나로).
- Redis 키 : `maze:rank:stage:{stageId}` (Sorted Set, member = matchId), `maze:match:{matchId}` (Hash, 표시용 정보)

### 접속 정보 — `GameServer/dbsettings.json`

주소는 위 표대로 localhost 로 고정이고, 계정·비밀번호만 PC 마다 다릅니다.
GitHub 에는 [GameServer/dbsettings.example.json](GameServer/dbsettings.example.json) 만 있고 실제 `dbsettings.json` 은 `.gitignore` 입니다.

- **아무것도 안 해도 됩니다.** 서버를 처음 켜면 example 을 복사해 `GameServer/dbsettings.json` 을 만들고 (`root`, 비밀번호 없음),
  MySQL 로그인이 실패하면 콘솔에서 **비밀번호를 물어본 뒤 그 파일에 저장**합니다 (최대 3번, 엔터만 누르면 DB 없이 실행).
- 직접 넣고 싶으면 `dbsettings.example.json` 을 같은 폴더에 `dbsettings.json` 으로 복사하고 `MySql.User` / `MySql.Password` 를 고치면 됩니다.
- `maze_escape` DB 가 없으면 서버가 **schema.sql → seed.sql 을 자동으로 실행**합니다. 손으로 만들려면:
  ```bash
  mysql -u root -p < sql/schema.sql
  ```
  ```bash
  mysql -u root -p maze_escape < sql/seed.sql
  ```
  (schema.sql 은 `DROP` 후 다시 만들기 때문에 기존 기록이 지워집니다.)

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
   다른 PC 의 서버에 붙으려면 `dotnet run --project MazeClient -- 192.168.0.10` 처럼 IP 를 줍니다 (기본 127.0.0.1).
4. 클라이언트 A : 닉네임 → `1` 방 만들기 → 스테이지 번호 → 입장 코드 확인
   클라이언트 B : 닉네임 → `2` 코드로 입장 → 코드 입력 → 바로 게임 시작
5. 로비에서 `3` 을 누르면 스테이지별 랭킹 TOP 10 을 볼 수 있습니다.
6. 서버 종료는 `Ctrl+C` (저장 큐에 남은 작업을 최대 5초 기다렸다가 끝납니다).

Visual Studio 2022 에서는 `MazeEscape.sln` 을 열고 GameServer 를 시작한 뒤, MazeClient 를 "새 인스턴스 시작" 으로 두 번 띄워도 됩니다.

### 게임 중 키

| 키 | 동작 |
|---|---|
| `W A S D` / 방향키 | 한 칸 이동 (클라는 120ms 에 한 칸만 보냄) |
| `H` | **스피드핵 시연** — 이동 입력 10개를 한 번에 보냄. 서버가 2칸만 받아 주고 나머지는 거부, 서버 콘솔에 `[치팅 의심]` |
| `L` | **인공 지연** 0 → 100 → 200ms (UDP 왕복). 지연이 있어도 내 캐릭터는 예측으로 바로 움직임 |
| `I` | 상대 **보간 끄기/켜기** — 끄면 상대가 칸 단위로 툭툭 끊겨 움직이는 것을 비교할 수 있음 |
| `Q` / `Esc` | 게임에서 나가기 (상대에게 PARTNER_LEFT) |

화면 아래 `[예측]`, `[보간]`, `[UDP]` 줄에 보낸 seq / 서버가 처리한 seq / 확인 대기 입력 / 보정 횟수 / 렌더 틱 / 늦게 와서 버린 STATE 수가 나옵니다.

## 배운 내용 1~6 이 들어간 곳

### 1. TCP 길이 머리말 · async

| 내용 | 위치 |
|---|---|
| `[4바이트 길이][JSON 본문]` 프레임 만들기 | [GameServer/Network/PacketHelper.cs](GameServer/Network/PacketHelper.cs) `Frame()` (26행) |
| 길이만큼 다 읽을 때까지 반복해서 읽기 (TCP 는 경계가 없음), 본문 16KB 초과 차단 | 같은 파일 `ReceiveAsync()` (55행), `ReadExactAsync()` (70행) |
| 세션마다 `async` 수신 루프, 패킷 하나가 실패해도 연결 유지 | [GameServer/Network/ClientSession.cs](GameServer/Network/ClientSession.cs) `RunAsync()` (67행) |
| 보내기는 `Channel` 큐 + 전용 `SendLoopAsync` 하나 (동시에 두 번 보내서 섞이는 것 방지) | 같은 파일 `Send()` (105행), `SendLoopAsync()` (111행) |
| 패킷 종류 분기, 로그인 전 패킷 거부 | [GameServer/Network/PacketRouter.cs](GameServer/Network/PacketRouter.cs) |
| 클라이언트 쪽 같은 형식 수신 | [MazeClient/Net/Connection.cs](MazeClient/Net/Connection.cs) `TcpReceiveLoopAsync()` (92행), `ReadExactAsync()` (120행) |
| 패킷 정의 | [Shared/Protocol.cs](Shared/Protocol.cs) |

### 2. UDP 위치 동기화 · 보간

| 내용 | 위치 |
|---|---|
| UDP 소켓, `HELLO|id|token` 으로 주소 등록 (TCP 로그인 때 받은 토큰 확인) | [GameServer/Network/UdpServer.cs](GameServer/Network/UdpServer.cs) `HandleHello()` (134행) |
| `MOVE|id|seq|dir` 받기, 등록된 주소가 아니면 버림(사칭 방지) | 같은 파일 `HandleMove()` (110행) |
| 매 틱 `STATE|tick|id,x,y,ack|...` 를 방의 두 사람에게 보냄 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `SendState()` (380행) |
| 클라이언트 UDP 수신, 오래된 틱 STATE 버림 | [MazeClient/Net/Connection.cs](MazeClient/Net/Connection.cs) `UdpReceiveLoopAsync()` (190행), [MazeClient/InGame.cs](MazeClient/InGame.cs) `HandleUdpGame()` |
| **상대 위치 스냅샷 보간** — 100ms 전 서버 시각을 그리고, 칸과 칸 사이를 이동 시간(100ms)에 걸쳐 선형 보간, 재시작 순간이동은 보간 안 함 | [MazeClient/Interpolation.cs](MazeClient/Interpolation.cs) `Interpolator.Add()` / `Sample()` |

### 3. 서버 권위 · 틱 루프 · 치팅 방어 · 클라 예측

| 내용 | 위치 |
|---|---|
| 게임 상태를 바꾸는 스레드는 **틱 루프 하나뿐** (33ms 고정 간격, 다른 스레드는 `Post()` 로 일을 넘김) | [GameServer/Game/GameLoop.cs](GameServer/Game/GameLoop.cs) `Run()` (51행), `RunOneTick()` (83행) |
| 틱마다 입력 처리 → 사망이면 재시작 → 둘 다 도착이면 클리어 → STATE 전송 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `Tick()` (145행) |
| 서버 판정 : 벽 → 장애물 → 코인 → 종점 순서 | 같은 파일 `ProcessMove()` (164행), `ResolveTile()` (210행), `Restart()` (253행), [Shared/MazeRules.cs](Shared/MazeRules.cs) `TryStep()` |
| **이동 속도 제한** — 토큰 버킷 (100ms 에 1칸, 최대 2칸 몰아서), 넘치면 거부 + `[치팅 의심]` 로그 | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) 178~196행, 상수는 [Shared/MazeRules.cs](Shared/MazeRules.cs) `MOVE_INTERVAL_MS`, `MOVE_BURST` |
| 중복·순서 뒤바뀐 seq 버림, 재시작 대기·도착 후 입력 무시 | 같은 파일 `ProcessMove()` |
| **클라 예측 + 서버 재조정** — 보내자마자 내 화면에서 움직이고, STATE 의 ack 까지 확인된 입력은 지우고 남은 입력을 서버 위치 위에 다시 적용 | [MazeClient/Prediction.cs](MazeClient/Prediction.cs) `ApplyLocal()`, `Reconcile()` |

### 4. MySQL · 판 종료 시 트랜잭션 저장 · 저장 큐

| 내용 | 위치 |
|---|---|
| 스키마 / 시드(맵 데이터) | [sql/schema.sql](sql/schema.sql), [sql/seed.sql](sql/seed.sql) |
| 시작 시 DB 없으면 자동 생성, `stages`·`item_types` 를 메모리로 로드 | [GameServer/Data/MySqlStore.cs](GameServer/Data/MySqlStore.cs) `InitAsync()` (51행), `EnsureSchemaAsync()` (137행), `LoadStagesAsync()` (177행) |
| 접속 기록 (`players` 의 joined_at / left_at) | 같은 파일 `InsertPlayerAsync()` (224행), `MarkPlayerLeftAsync()` (236행) |
| **판 종료 시 트랜잭션** — `matches` 1행 + `match_results` 2행을 한 트랜잭션으로, 실패하면 Rollback | 같은 파일 `SaveMatchAsync()` (251행, BeginTransaction 254 / Commit 287 / Rollback 291) |
| **저장 큐** — 틱 루프는 `Enqueue` 만 하고 끝, 백그라운드 작업 하나가 순서대로 저장 (실패 시 3번 재시도, 종료 시 남은 작업 비우기) | [GameServer/Data/SaveQueue.cs](GameServer/Data/SaveQueue.cs) `Enqueue()`, `RunAsync()` (64행), `SaveMatchAsync()` (115행), `FlushAsync()` (58행) |
| 판 기록을 만드는 곳 (클리어 / 중간 이탈) | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) `Clear()`, `Abandon()` → `SaveQueue.Enqueue(new MatchEndedJob(...))` |

### 5. Redis Sorted Set 스테이지별 랭킹

| 내용 | 위치 |
|---|---|
| 스테이지마다 Sorted Set 하나 (`maze:rank:stage:{id}`), 점수 = 팀점수 → 짧은 시간 → 적은 시도 순으로 한 숫자에 합침 | [GameServer/Data/RedisRanking.cs](GameServer/Data/RedisRanking.cs) `Score()` (42행) |
| 클리어 저장 후 `ZADD`, `ZREVRANK` 로 이번 판 순위, `ZREVRANGE` 로 TOP 10 | 같은 파일 `AddAsync()` (85행), `RankOfAsync()` (100행), `TopAsync()` (109행) |
| 서버 시작 시 MySQL `v_rankings` 로 Redis 다시 채우기 (Redis 가 비어도 복구) | 같은 파일 `RebuildAsync()` (74행) |
| 순위를 CLEAR_RANK 로 두 사람에게 보냄, Redis 가 없으면 MySQL 로 계산 | [GameServer/Data/SaveQueue.cs](GameServer/Data/SaveQueue.cs) `SaveMatchAsync()`, `NotifyRank()` |
| 로비 랭킹 요청 (Redis → 안 되면 MySQL) | [GameServer/Game/Lobby.cs](GameServer/Game/Lobby.cs) `HandleRankingAsync()` |
| 결과 화면 순위·TOP 10, 로비 랭킹 화면 | [MazeClient/InGame.cs](MazeClient/InGame.cs) `RenderResultRank()`, [MazeClient/Program.cs](MazeClient/Program.cs) `RenderRanking()` |

### 6. MongoDB 판 로그 (이동 궤적 · 코인 획득 · 사망 위치)

| 내용 | 위치 |
|---|---|
| 판 진행 중 로그 쌓기 — 이동 (`moves`), 출발점 (`spawns`), 코인·보석 획득 (`pickups`), 사망 위치 (`deaths`) | [GameServer/Game/Room.cs](GameServer/Game/Room.cs) 204행 / 227행 / 262행, 구조는 [GameServer/Data/MatchRecord.cs](GameServer/Data/MatchRecord.cs) `MatchLog` |
| 판 하나 = 문서 하나 (`match_logs`, `_id` = matchId) 로 저장 (저장 큐에서 MySQL 다음에) | [GameServer/Data/MongoLog.cs](GameServer/Data/MongoLog.cs) `SaveAsync()` (64행) |
| 인덱스 (스테이지+종료 시각, 플레이어) | 같은 파일 `InitAsync()` (32행) |

확인 예시 (mongosh):

```js
use maze_escape
db.match_logs.find({}, { status: 1, attempts: 1, "pickups": 1, "deaths": 1 }).sort({ _id: -1 }).limit(1)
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
  Interpolation.cs     상대 보간
Shared/                서버·클라 공용 (포트, 패킷, 게임 규칙 상수)
sql/                   schema.sql, seed.sql
docs/                  기획서, ERD, 화면 흐름
```
