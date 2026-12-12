using System;
using System.Collections.Generic;
using System.Linq;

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
            foreach (ClientSession m in Members) Players.Add(new PlayerState(m));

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
