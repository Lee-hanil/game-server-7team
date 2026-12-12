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
            StartedAt = DateTime.UtcNow;
            StartedMs = nowMs;

            Players.Clear();
            foreach (ClientSession m in Members) Players.Add(new PlayerState(m) { LastRefill = nowMs });

            Grid = Stage.CreateGrid();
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

            SendState(tick);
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
