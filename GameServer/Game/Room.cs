using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace MazeEscape
{
    public enum RoomState { Waiting, Playing, Ended }

    /// <summary>게임 중인 플레이어 한 명의 상태 (메모리). 게임 루프 스레드에서만 읽고 씁니다.</summary>
    public class PlayerState
    {
        public ClientSession Session { get; }
        public int PlayerId => Session.PlayerId;
        public string Nickname => Session.Nickname;

        /// <summary>이 사람이 누를 수 있는 키 ("WS" 또는 "AD")</summary>
        public string Keys { get; }

        /// <summary>마지막으로 받은(처리한) 입력 seq. 이 번호 이하는 중복·역순이라 버리고, STATE 의 ack 로 돌려줍니다.</summary>
        public int LastSeq { get; set; }

        // ── 입력 개수 제한 (토큰 버킷) ──
        //   100ms 마다 토큰 1개가 차고 최대 INPUT_BURST 개까지 모입니다. 방향을 한 번 바꿀 때 1개를 씁니다.
        //   사람 손으로는 넘기 어렵고, 입력을 마구 쏟아내는 조작 클라이언트는 여기서 걸립니다.
        public double Tokens     { get; set; } = MazeRules.INPUT_BURST;
        public long   LastRefill { get; set; }
        public int    Violations { get; set; }
        public long   LastWarnMs { get; set; }

        // ── 이번 시도 기록 (사망하면 0 으로) ──
        /// <summary>이 사람이 방향을 정하고 있을 때 먹은 코인</summary>
        public int Score { get; set; }
        public int Coins { get; set; }

        // ── 판 전체 기록 (재시작해도 유지) ──
        /// <summary>이 사람 방향일 때 부딪힌 횟수</summary>
        public int Deaths { get; set; }
        /// <summary>방향을 바꾼 횟수</summary>
        public int Turns  { get; set; }

        public PlayerState(ClientSession session, string keys)
        {
            Session = session;
            Keys    = keys;
        }
    }

    /// <summary>
    /// 방 하나 = 한 판. 게임 루프 스레드에서만 읽고 씁니다.
    ///
    /// [배운 내용 3] 서버 권위 — 캐릭터 위치·방향·충돌·코인·클리어는 전부 여기서만 정합니다.
    /// 클라이언트는 방향 키만 보내고, 위치는 서버가 STATE 로 알려 줍니다.
    /// </summary>
    public class Room
    {
        public const int CAPACITY = 2;

        public string Code  { get; }
        public Stage  Stage { get; }
        public ClientSession Host { get; }
        public RoomState State { get; private set; } = RoomState.Waiting;
        /// <summary>혼자 연습 방 : 한 명이 W·A·S·D 를 다 맡고, 판 기록은 DB·랭킹에 저장하지 않습니다</summary>
        public bool Practice { get; }

        public List<ClientSession> Members { get; } = new();

        // ── 판 정보 ──
        public long     MatchId   { get; private set; }
        public int      Attempt   { get; private set; }
        public DateTime StartedAt { get; private set; }
        public long     StartedMs { get; private set; }
        public MazeGrid Grid      { get; private set; } = null!;
        public List<PlayerState> Players { get; } = new();

        // ── 두 사람이 같이 움직이는 캐릭터 하나 ──
        public int    CharX  { get; private set; }
        public int    CharY  { get; private set; }
        /// <summary>W/A/S/D, 출발 전에는 "-"</summary>
        public string Dir    { get; private set; } = MazeRules.NO_DIR;
        /// <summary>한번 출발하면 부딪히거나 클리어할 때까지 멈추지 않습니다</summary>
        public bool   Moving { get; private set; }
        /// <summary>다음 한 칸을 나아갈 서버 틱</summary>
        public long   NextStepTick { get; private set; }
        /// <summary>지금 방향을 정한 사람</summary>
        private PlayerState? _steerer;

        /// <summary>사망 후 이 시각까지는 방향 입력을 받지 않습니다 (어디서 부딪혔는지 보여주는 시간)</summary>
        public long FrozenUntilMs { get; private set; }

        /// <summary>이번 틱에 일어난 일</summary>
        private (string Cause, int X, int Y)? _crash;
        private bool _reachedGoal;

        /// <summary>판 로그 (MongoDB 로 저장). 게임 중에는 메모리에만 쌓습니다.</summary>
        private MatchLog _log = new();

        /// <summary>판이 시작된 뒤 지난 ms (로그 시각)</summary>
        private long T(long nowMs) => nowMs - StartedMs;

        /// <summary>이번 틱에 처리할 방향 입력 (도착한 순서 그대로)</summary>
        private readonly List<(PlayerState Player, int Seq, string Dir)> _inputs = new();

        public Room(string code, Stage stage, ClientSession host, bool practice = false)
        {
            Code     = code;
            Stage    = stage;
            Host     = host;
            Practice = practice;
            Members.Add(host);
        }

        // ═══════════════════════════════════════
        // 게임 시작 — 2명이 모이면 (혼자 연습은 방을 만들자마자) RoomManager 가 부릅니다
        // ═══════════════════════════════════════
        public void StartGame(long nowMs)
        {
            State     = RoomState.Playing;
            // 연습 판은 저장하지 않으므로 판 번호를 쓰지 않습니다 (DB 의 판 번호가 비지 않게)
            MatchId   = Practice ? 0 : Ids.NextMatchId();
            Attempt   = 1;
            StartedAt = DateTime.Now;
            StartedMs = nowMs;

            // 방장(먼저 들어온 사람) = W·S, 들어온 사람 = A·D, 혼자 연습 = W·A·S·D
            Players.Clear();
            for (int i = 0; i < Members.Count; i++)
                Players.Add(new PlayerState(Members[i], Practice ? MazeRules.PRACTICE_KEYS : MazeRules.KeysFor(i)) { LastRefill = nowMs });

            Grid = Stage.CreateGrid();
            _log = new MatchLog();
            PlaceAtStart();

            Broadcast(new GameStart
            {
                MatchId    = MatchId,
                StageId    = Stage.Id,
                StageName  = Stage.Name,
                Width      = Grid.Width,
                Height     = Grid.Height,
                Rows       = Grid.ToRows(),
                Players    = Players.Select(p => new PlayerSlot { PlayerId = p.PlayerId, Nickname = p.Nickname, Keys = p.Keys }).ToList(),
                StartX     = CharX,
                StartY     = CharY,
                Practice   = Practice,
                Attempt    = Attempt,
                TickMs     = MazeRules.TICK_MS,
                StepMs     = Stage.StepMs,
                StepTicks  = Stage.StepTicks,
                ItemScores = ItemCatalog.Scores(),
            });

            Log.Good($"[게임] {Code} 시작 - {(Practice ? "혼자 연습" : $"판 #{MatchId}")} 스테이지 {Stage.Name} (한 칸 {Stage.StepMs}ms) : " +
                     string.Join(", ", Players.Select(p => $"{p.Nickname}={p.Keys}")));
        }

        // ═══════════════════════════════════════
        // 방향 입력 — UDP 수신 스레드가 Post 한 것을 게임 루프가 여기 넣습니다
        // ═══════════════════════════════════════
        public void EnqueueMove(ClientSession session, int seq, string dir)
        {
            if (State != RoomState.Playing) return;
            PlayerState? p = Players.Find(x => x.Session == session);
            if (p != null) _inputs.Add((p, seq, dir));
        }

        // ═══════════════════════════════════════
        // 틱 — 게임 루프가 33ms 마다 부릅니다
        // ═══════════════════════════════════════
        public void Tick(long nowMs, long tick)
        {
            if (State != RoomState.Playing) return;

            // 1. 이번 틱까지 도착한 방향 입력을 도착 순서대로 적용합니다 (마지막 입력이 이깁니다)
            foreach (var (p, seq, dir) in _inputs)
                ProcessInput(p, seq, dir, nowMs, tick);
            _inputs.Clear();

            // 2. 나아갈 때가 되었으면 한 칸 (속도는 서버가 정한 간격뿐 — 클라가 빨리 가게 할 방법이 없습니다)
            if (Moving && tick >= NextStepTick)
                StepCharacter(nowMs, tick);

            // 3. 부딪혔으면 둘 다 재시작, 종점이면 클리어
            if (_crash != null)    Restart(nowMs, tick);
            else if (_reachedGoal) Clear(nowMs);

            if (State == RoomState.Playing) SendState(tick);
        }

        private void ProcessInput(PlayerState p, int seq, string dir, long nowMs, long tick)
        {
            UdpServer udp = GameServer.Instance.Udp;

            // UDP 는 순서가 바뀌거나 중복될 수 있습니다. 이미 처리한 번호 이하는 버립니다.
            if (seq <= p.LastSeq)
            {
                udp.CountDropped();
                return;
            }
            p.LastSeq = seq;

            // 재시작 대기 중에는 받지 않습니다
            if (nowMs < FrozenUntilMs) return;

            // ── 치팅 방어 1 : 자기 키만 ──
            //   정상 클라이언트는 상대 키를 보내지 않습니다. 보냈다면 조작된 클라이언트입니다.
            if (!p.Keys.Contains(dir))
            {
                Reject(p, seq, dir, nowMs, "FOREIGN_KEY", $"자기 키가 아닌 '{dir}' 를 보냈습니다 (맡은 키 {p.Keys})");
                return;
            }

            // ── 치팅 방어 2 : 입력 개수 제한 (토큰 버킷) ──
            p.Tokens = Math.Min(MazeRules.INPUT_BURST,
                                p.Tokens + (nowMs - p.LastRefill) / (double)MazeRules.INPUT_INTERVAL_MS);
            p.LastRefill = nowMs;
            if (p.Tokens < 1)
            {
                Reject(p, seq, dir, nowMs, "TOO_FAST",
                       $"방향 입력이 너무 빠릅니다 (초당 {1000 / MazeRules.INPUT_INTERVAL_MS}번 제한)");
                return;
            }
            p.Tokens -= 1;

            Dir = dir;
            _steerer = p;
            p.Turns++;
            udp.CountApplied();
            _log.Inputs.Add(new InputLog(T(nowMs), Attempt, p.PlayerId, seq, dir, "OK"));

            // 첫 입력이면 바로 출발합니다
            if (!Moving)
            {
                Moving = true;
                NextStepTick = tick;
            }
        }

        private void Reject(PlayerState p, int seq, string dir, long nowMs, string result, string why)
        {
            p.Violations++;
            GameServer.Instance.Udp.CountRejected();

            if (++_log.RejectedCount <= MatchLog.MAX_REJECTED_LOGS)
                _log.Inputs.Add(new InputLog(T(nowMs), Attempt, p.PlayerId, seq, dir, result));

            // 로그가 넘치지 않게 2초에 한 번만 경고합니다
            if (nowMs - p.LastWarnMs > 2000)
            {
                p.LastWarnMs = nowMs;
                Log.Warn($"[치팅 의심] {p.Session.Tag} {why} - 거부 (이 판에서 {p.Violations}건)");
            }
        }

        /// <summary>캐릭터를 지금 방향으로 한 칸. 판정 순서: 벽(사망) → 장애물(사망) → 코인(획득) → 종점(클리어)</summary>
        private void StepCharacter(long nowMs, long tick)
        {
            NextStepTick = tick + Stage.StepTicks;

            if (!MazeRules.TryStep(Grid, CharX, CharY, Dir, out int nx, out int ny))
            {
                _crash = ("WALL", nx, ny);
                return;
            }

            CharX = nx;
            CharY = ny;
            _log.Moves.Add(new MoveLog(T(nowMs), Attempt, _steerer?.PlayerId ?? 0, Dir, nx, ny));

            char tile = Grid[nx, ny];

            if (tile == Tile.Obstacle)
            {
                _crash = ("OBSTACLE", nx, ny);
                return;
            }

            ItemType? item = ItemCatalog.FindByTile(tile);
            if (item != null && _steerer != null)
            {
                // 코인 점수는 그 순간 방향을 정하고 있던 사람 몫입니다 (팀 점수는 두 명 합)
                PlayerState p = _steerer;
                Grid[nx, ny] = Tile.Empty;
                p.Score += item.Score;
                p.Coins++;
                _log.Pickups.Add(new PickupLog(T(nowMs), Attempt, p.PlayerId, item.Id, item.Code, item.Score, nx, ny, DateTime.Now));

                Broadcast(new CoinPicked
                {
                    PlayerId    = p.PlayerId,
                    X           = nx,
                    Y           = ny,
                    Tile        = tile,
                    ItemScore   = item.Score,
                    PlayerScore = p.Score,
                    TeamScore   = Players.Sum(x => x.Score),
                });
                return;
            }

            if (tile == Tile.Goal) _reachedGoal = true;
        }

        // ═══════════════════════════════════════
        // 부딪힘 → 둘 다 재시작
        // ═══════════════════════════════════════
        private void Restart(long nowMs, long tick)
        {
            var (cause, dx, dy) = _crash!.Value;
            _crash = null;
            PlayerState? steerer = _steerer;

            // 1. 부딪힐 때 방향을 정한 사람의 사고 횟수 +1
            if (steerer != null) steerer.Deaths++;
            _log.Deaths.Add(new DeathLog(T(nowMs), Attempt, steerer?.PlayerId ?? 0, cause, dx, dy, DateTime.Now));

            // 2. 시도 횟수 +1
            Attempt++;

            // 3. 이번 시도 코인을 두 명 모두 0 으로, 맵의 코인 전부 다시 배치
            Grid = Stage.CreateGrid();
            foreach (PlayerState p in Players)
            {
                p.Score  = 0;
                p.Coins  = 0;
                p.Tokens = MazeRules.INPUT_BURST;
            }

            // 4. 출발점으로 (멈춘 상태, 다음 입력에 다시 출발)
            PlaceAtStart();
            FrozenUntilMs = nowMs + MazeRules.RESPAWN_FREEZE_MS;

            // 5. 사망 알림과 새 출발 위치
            Broadcast(new PlayerDied
            {
                SteeredBy = steerer?.PlayerId ?? 0,
                Cause     = cause,
                DeathX    = dx,
                DeathY    = dy,
                Attempt   = Attempt,
                StartX    = CharX,
                StartY    = CharY,
                Coins     = CoinPositions(),
                FreezeMs  = MazeRules.RESPAWN_FREEZE_MS,
                Tick      = tick,
            });

            Log.Info($"[게임] {Code} {(cause == "WALL" ? "벽" : "장애물")}에 부딪힘 ({dx},{dy}) " +
                     $"- 방향 {steerer?.Nickname ?? "?"} → 시도 {Attempt}");
        }

        private List<CoinPos> CoinPositions()
        {
            var list = new List<CoinPos>();
            for (int y = 0; y < Grid.Height; y++)
                for (int x = 0; x < Grid.Width; x++)
                    if (Tile.IsItem(Grid[x, y])) list.Add(new CoinPos { X = x, Y = y, Tile = Grid[x, y] });
            return list;
        }

        // ═══════════════════════════════════════
        // 게임 중 이탈 — 판 종료 (ABANDON, 랭킹에 안 들어감)
        // ═══════════════════════════════════════
        public void Abandon(ClientSession leaver, long nowMs)
        {
            State = RoomState.Ended;

            foreach (ClientSession m in Members)
                if (m != leaver) m.Send(new PartnerLeft { Nickname = leaver.Nickname });

            if (Practice)
            {
                Log.Info($"[게임] {Code} 혼자 연습 끝 - {leaver.Tag} 가 나감 (시도 {Attempt}, 저장 안 함)");
                return;
            }

            Log.Warn($"[게임] {Code} 판 #{MatchId} 중간 이탈 - {leaver.Tag} 가 나감 (시도 {Attempt}, {nowMs - StartedMs}ms)");

            SaveQueue.Enqueue(new MatchEndedJob(BuildRecord("ABANDON", null)));
        }

        /// <summary>판이 끝난 순간의 기록을 저장 큐로 넘길 객체로 복사합니다 (이후 방 상태와 무관하게 저장)</summary>
        private MatchRecord BuildRecord(string status, long? clearTimeMs) => new()
        {
            MatchId     = MatchId,
            StageId     = Stage.Id,
            StageName   = Stage.Name,
            RoomCode    = Code,
            Status      = status,
            Attempts    = Attempt,
            StartedAt   = StartedAt,
            EndedAt     = DateTime.Now,
            ClearTimeMs = clearTimeMs,
            TeamScore   = Players.Sum(p => p.Score),
            Log         = _log,
            Players     = Players.Select(p => new MatchPlayer
            {
                PlayerId = p.PlayerId,
                Nickname = p.Nickname,
                Keys     = p.Keys,
                Coins    = p.Coins,
                Score    = p.Score,
                Deaths   = p.Deaths,
                Turns    = p.Turns,
                Session  = p.Session,
            }).ToList(),
        };

        // ═══════════════════════════════════════
        // 클리어
        // ═══════════════════════════════════════
        private void Clear(long nowMs)
        {
            State = RoomState.Ended;
            Moving = false;
            long clearTimeMs = nowMs - StartedMs;   // 재시작해도 리셋하지 않고 판 시작부터 잽니다
            int teamScore = Players.Sum(p => p.Score);

            Broadcast(new StageClear
            {
                MatchId     = MatchId,
                StageId     = Stage.Id,
                StageName   = Stage.Name,
                TeamScore   = teamScore,
                ClearTimeMs = clearTimeMs,
                Attempts    = Attempt,
                Players     = Players.Select(p => new PlayerResult
                {
                    PlayerId = p.PlayerId,
                    Nickname = p.Nickname,
                    Coins    = p.Coins,
                    Score    = p.Score,
                    Deaths   = p.Deaths,
                    Turns    = p.Turns,
                }).ToList(),
            });

            if (Practice)
            {
                // 연습은 랭킹·DB 에 넣지 않습니다 (두 명 공동 조작 기록만 순위에 들어감)
                Log.Good($"[게임] {Code} 혼자 연습 클리어 - 점수 {teamScore}, {clearTimeMs}ms, 시도 {Attempt} (저장 안 함)");
                return;
            }

            Log.Good($"[게임] {Code} 클리어! 판 #{MatchId} 팀 점수 {teamScore}, {clearTimeMs}ms, 시도 {Attempt}");

            // DB 저장은 저장 큐에 맡기고 게임 루프는 바로 다음 틱으로 갑니다
            SaveQueue.Enqueue(new MatchEndedJob(BuildRecord("CLEAR", clearTimeMs)));
        }

        /// <summary>
        /// [배운 내용 2] UDP 위치 동기화 — 매 틱 두 명에게 같은 상태를 보냅니다.
        ///   STATE|tick|x,y,dir,moving,nextStepTick,stepTicks,steererId|id,ack|id,ack
        /// 클라이언트는 이것으로 캐릭터를 그리고(보간), 자기 입력이 처리됐는지(ack) 확인합니다(예측 재조정).
        /// </summary>
        private void SendState(long tick)
        {
            var sb = new StringBuilder(96);
            sb.Append(UdpTag.STATE).Append('|').Append(tick).Append('|')
              .Append(CharX).Append(',').Append(CharY).Append(',').Append(Dir).Append(',')
              .Append(Moving ? 1 : 0).Append(',').Append(NextStepTick).Append(',')
              .Append(Stage.StepTicks).Append(',').Append(_steerer?.PlayerId ?? 0);
            foreach (PlayerState p in Players)
                sb.Append('|').Append(p.PlayerId).Append(',').Append(p.LastSeq);

            byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
            foreach (PlayerState p in Players)
            {
                EndPoint? ep = p.Session.UdpEndPoint;
                if (ep != null) GameServer.Instance.Udp.SendTo(data, ep);
            }
        }

        /// <summary>캐릭터를 출발점에 멈춘 채로 놓습니다. 다음 방향 입력에 출발합니다.</summary>
        private void PlaceAtStart()
        {
            (CharX, CharY) = Stage.Start;
            Dir      = MazeRules.NO_DIR;
            Moving   = false;
            _steerer = null;
            _reachedGoal = false;
            _log.Starts.Add(new StartLog(Attempt, CharX, CharY));
        }

        public void Broadcast(object packet)
        {
            foreach (ClientSession m in Members) m.Send(packet);
        }
    }
}
