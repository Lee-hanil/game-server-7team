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

        public int X { get; set; }
        public int Y { get; set; }

        /// <summary>마지막으로 받은(처리한) 이동 seq. 이 번호 이하는 중복·역순이라 버리고, STATE 의 ack 로 돌려줍니다.</summary>
        public int LastSeq { get; set; }

        // ── 이동 속도 제한 (토큰 버킷) ──
        //   100ms 마다 토큰 1개가 차고, 최대 MOVE_BURST 개까지 모입니다. 한 칸 움직일 때 1개를 씁니다.
        //   정상 클라이언트는 120ms 간격으로 보내므로 걸리지 않고,
        //   입력을 마구 보내는 조작 클라이언트는 초당 10칸 이상 움직일 수 없습니다.
        public double Tokens      { get; set; } = MazeRules.MOVE_BURST;
        public long   LastRefill  { get; set; }
        public int    Violations  { get; set; }
        public long   LastWarnMs  { get; set; }

        // ── 이번 시도 기록 (사망하면 0 으로) ──
        public int  Score   { get; set; }
        public int  Coins   { get; set; }
        public bool Arrived { get; set; }

        /// <summary>이번 틱에 장애물에 닿았는지</summary>
        public bool Dead    { get; set; }

        /// <summary>판 전체 사망 횟수 (재시작해도 유지)</summary>
        public int  Deaths  { get; set; }

        public PlayerState(ClientSession session)
        {
            Session = session;
        }
    }

    /// <summary>
    /// 방 하나 = 한 판. 게임 루프 스레드에서만 읽고 씁니다.
    /// </summary>
    public class Room
    {
        public const int CAPACITY = 2;

        private static readonly Random _rng = new();

        public string Code  { get; }
        public Stage  Stage { get; }
        public ClientSession Host { get; }
        public RoomState State { get; private set; } = RoomState.Waiting;

        public List<ClientSession> Members { get; } = new();

        // ── 판 정보 ──
        public long     MatchId   { get; private set; }
        public int      Attempt   { get; private set; }
        public DateTime StartedAt { get; private set; }
        public long     StartedMs { get; private set; }
        public MazeGrid Grid      { get; private set; } = null!;
        public List<PlayerState> Players { get; } = new();

        /// <summary>사망 후 이 시각까지는 이동 입력을 받지 않습니다 (누가 죽었는지 보여주는 시간)</summary>
        public long FrozenUntilMs { get; private set; }

        /// <summary>판 로그 (MongoDB 로 저장). 게임 중에는 메모리에만 쌓습니다.</summary>
        private MatchLog _log = new();

        /// <summary>판이 시작된 뒤 지난 ms (로그 시각)</summary>
        private long T(long nowMs) => nowMs - StartedMs;

        /// <summary>이번 틱에 처리할 이동 입력 (도착한 순서 그대로)</summary>
        private readonly List<(PlayerState Player, int Seq, string Dir)> _inputs = new();

        public Room(string code, Stage stage, ClientSession host)
        {
            Code  = code;
            Stage = stage;
            Host  = host;
            Members.Add(host);
        }

        // ═══════════════════════════════════════
        // 게임 시작 — 2명이 모이면 RoomManager 가 부릅니다
        // ═══════════════════════════════════════
        public void StartGame(long nowMs)
        {
            State     = RoomState.Playing;
            MatchId   = Ids.NextMatchId();
            Attempt   = 1;
            StartedAt = DateTime.Now;
            StartedMs = nowMs;

            Players.Clear();
            foreach (ClientSession m in Members) Players.Add(new PlayerState(m) { LastRefill = nowMs });

            Grid = Stage.CreateGrid();
            _log = new MatchLog();
            PlaceAtRandomSpawns();

            var start = new GameStart
            {
                MatchId        = MatchId,
                StageId        = Stage.Id,
                StageName      = Stage.Name,
                Width          = Grid.Width,
                Height         = Grid.Height,
                Rows           = Grid.ToRows(),
                Players        = Positions(),
                Attempt        = Attempt,
                TickMs         = MazeRules.TICK_MS,
                MoveIntervalMs = MazeRules.MOVE_INTERVAL_MS,
                ItemScores     = ItemCatalog.Scores(),
            };
            Broadcast(start);

            Log.Good($"[게임] {Code} 시작 - 판 #{MatchId} 스테이지 {Stage.Name} : " +
                     string.Join(", ", Players.Select(p => $"{p.Nickname}({p.X},{p.Y})")));
        }

        // ═══════════════════════════════════════
        // 이동 입력 — UDP 수신 스레드가 Post 한 것을 게임 루프가 여기 넣습니다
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

            // 들어온 순서대로 판정합니다. 그래서 두 명이 같은 칸(코인)으로 동시에 가도
            // 먼저 도착한 입력이 먼저 처리됩니다.
            foreach (var (p, seq, dir) in _inputs)
                ProcessMove(p, seq, dir, nowMs);
            _inputs.Clear();

            // 사망이 도착보다 우선입니다. 같은 틱에 한 명은 죽고 한 명은 종점에 닿아도 재시작합니다.
            if (Players.Any(p => p.Dead))
                Restart(nowMs);
            else if (Players.All(p => p.Arrived))
                Clear(nowMs);

            if (State == RoomState.Playing) SendState(tick);
        }

        private void ProcessMove(PlayerState p, int seq, string dir, long nowMs)
        {
            UdpServer udp = GameServer.Instance.Udp;

            // UDP 는 순서가 바뀌거나 중복될 수 있습니다. 이미 처리한 번호 이하는 버립니다.
            if (seq <= p.LastSeq)
            {
                udp.CountDropped();
                return;
            }
            p.LastSeq = seq;

            // 재시작 대기 중, 종점에서 기다리는 중, 이번 틱에 이미 죽었으면 움직이지 않습니다
            if (nowMs < FrozenUntilMs || p.Arrived || p.Dead) return;

            // ── 이동 속도 제한 ──
            p.Tokens = Math.Min(MazeRules.MOVE_BURST,
                                p.Tokens + (nowMs - p.LastRefill) / (double)MazeRules.MOVE_INTERVAL_MS);
            p.LastRefill = nowMs;

            if (p.Tokens < 1)
            {
                p.Violations++;
                udp.CountSpeedLimited();
                if (nowMs - p.LastWarnMs > 2000)
                {
                    p.LastWarnMs = nowMs;
                    Log.Warn($"[치팅 의심] {p.Session.Tag} 이동 입력이 너무 빠릅니다 " +
                             $"(초당 {1000 / MazeRules.MOVE_INTERVAL_MS}칸 제한, 지금까지 {p.Violations}건 거부)");
                }
                return;
            }
            p.Tokens -= 1;

            // ── 벽 확인 ── (서버가 판정하므로 클라이언트가 벽을 뚫을 수 없습니다)
            if (!MazeRules.TryStep(Grid, p.X, p.Y, dir, out int nx, out int ny)) return;

            p.X = nx;
            p.Y = ny;
            udp.CountApplied();
            _log.Moves.Add(new MoveLog(T(nowMs), Attempt, p.PlayerId, nx, ny));

            ResolveTile(p, nowMs);
        }

        /// <summary>들어간 칸의 효과: 장애물(사망) → 코인(획득) → 종점(도착)</summary>
        private void ResolveTile(PlayerState p, long nowMs)
        {
            char tile = Grid[p.X, p.Y];

            if (tile == Tile.Obstacle)
            {
                p.Dead = true;
                return;
            }

            ItemType? item = ItemCatalog.FindByTile(tile);
            if (item != null)
            {
                // 먹은 코인은 맵에서 지웁니다. 같은 틱에 상대가 뒤이어 들어와도 이미 빈칸입니다.
                Grid[p.X, p.Y] = Tile.Empty;
                p.Score += item.Score;
                p.Coins++;
                _log.Pickups.Add(new PickupLog(T(nowMs), Attempt, p.PlayerId, item.Id, item.Code, item.Score, p.X, p.Y, DateTime.Now));

                Broadcast(new CoinPicked
                {
                    PlayerId    = p.PlayerId,
                    X           = p.X,
                    Y           = p.Y,
                    Tile        = tile,
                    ItemScore   = item.Score,
                    PlayerScore = p.Score,
                    TeamScore   = Players.Sum(x => x.Score),
                });
                return;
            }

            if (tile == Tile.Goal)
            {
                p.Arrived = true;
                Broadcast(new PlayerArrived { PlayerId = p.PlayerId });
                Log.Info($"[게임] {Code} {p.Session.Tag} 종점 도착, 상대를 기다립니다");
            }
        }

        // ═══════════════════════════════════════
        // 사망 → 두 명 모두 재시작
        // ═══════════════════════════════════════
        private void Restart(long nowMs)
        {
            var dead = Players.Where(p => p.Dead).ToList();
            var deathPositions = dead.Select(p => new PlayerPos { PlayerId = p.PlayerId, Nickname = p.Nickname, X = p.X, Y = p.Y }).ToList();

            // 1. 죽은 사람 사망 횟수 +1 (동시에 죽으면 둘 다)
            foreach (PlayerState p in dead)
            {
                p.Deaths++;
                _log.Deaths.Add(new DeathLog(T(nowMs), Attempt, p.PlayerId, p.X, p.Y, DateTime.Now));
            }

            // 2. 시도 횟수 +1 (동시에 죽어도 한 번만)
            Attempt++;

            // 3. 이번 시도 코인을 두 명 모두 0 으로, 맵의 코인 전부 다시 배치
            Grid = Stage.CreateGrid();
            foreach (PlayerState p in Players)
            {
                p.Score   = 0;
                p.Coins   = 0;
                p.Arrived = false;
                p.Dead    = false;
                p.Tokens  = MazeRules.MOVE_BURST;
            }

            // 4. 서로 다른 출발점에 다시 랜덤 배치
            PlaceAtRandomSpawns();
            FrozenUntilMs = nowMs + MazeRules.RESPAWN_FREEZE_MS;

            // 5. 사망 알림과 새 출발 위치
            Broadcast(new PlayerDied
            {
                DeadPlayerIds  = dead.Select(p => p.PlayerId).ToList(),
                DeathPositions = deathPositions,
                Attempt        = Attempt,
                Positions      = Positions(),
                Coins          = CoinPositions(),
                FreezeMs       = MazeRules.RESPAWN_FREEZE_MS,
            });

            Log.Info($"[게임] {Code} 사망 : {string.Join(", ", deathPositions.Select(d => $"{d.Nickname}({d.X},{d.Y})"))} → 시도 {Attempt}");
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
                Coins    = p.Coins,
                Score    = p.Score,
                Deaths   = p.Deaths,
                Session  = p.Session,
            }).ToList(),
        };

        // ═══════════════════════════════════════
        // 클리어
        // ═══════════════════════════════════════
        private void Clear(long nowMs)
        {
            State = RoomState.Ended;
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
                }).ToList(),
            });

            Log.Good($"[게임] {Code} 클리어! 판 #{MatchId} 팀 점수 {teamScore}, {clearTimeMs}ms, 시도 {Attempt}");

            // DB 저장은 저장 큐에 맡기고 게임 루프는 바로 다음 틱으로 갑니다
            SaveQueue.Enqueue(new MatchEndedJob(BuildRecord("CLEAR", clearTimeMs)));
        }

        /// <summary>STATE|tick|id,x,y,ack|id,x,y,ack 를 두 명에게 UDP 로 보냅니다.</summary>
        private void SendState(long tick)
        {
            var sb = new StringBuilder(64);
            sb.Append(UdpTag.STATE).Append('|').Append(tick);
            foreach (PlayerState p in Players)
                sb.Append('|').Append(p.PlayerId).Append(',').Append(p.X).Append(',').Append(p.Y).Append(',').Append(p.LastSeq);

            byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
            foreach (PlayerState p in Players)
            {
                EndPoint? ep = p.Session.UdpEndPoint;
                if (ep != null) GameServer.Instance.Udp.SendTo(data, ep);
            }
        }

        /// <summary>출발점 후보 중 서로 다른 칸을 랜덤으로 골라 한 명씩 놓습니다.</summary>
        private void PlaceAtRandomSpawns()
        {
            var picks = Stage.Spawns.OrderBy(_ => _rng.Next()).Take(Players.Count).ToList();
            for (int i = 0; i < Players.Count; i++)
            {
                Players[i].X = picks[i].X;
                Players[i].Y = picks[i].Y;
                _log.Spawns.Add(new SpawnLog(Attempt, Players[i].PlayerId, picks[i].X, picks[i].Y));
            }
        }

        public List<PlayerPos> Positions() =>
            Players.Select(p => new PlayerPos { PlayerId = p.PlayerId, Nickname = p.Nickname, X = p.X, Y = p.Y }).ToList();

        public void Broadcast(object packet)
        {
            foreach (ClientSession m in Members) m.Send(packet);
        }
    }
}
