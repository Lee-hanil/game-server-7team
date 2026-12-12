using System;
using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>판 하나가 끝났을 때 저장 큐로 넘기는 기록 (게임 루프 → 저장 스레드)</summary>
    public class MatchRecord
    {
        public long     MatchId     { get; init; }
        public int      StageId     { get; init; }
        public string   StageName   { get; init; } = "";
        public string   RoomCode    { get; init; } = "";
        /// <summary>CLEAR / ABANDON</summary>
        public string   Status      { get; init; } = "";
        public int      Attempts    { get; init; }
        public DateTime StartedAt   { get; init; }
        public DateTime EndedAt     { get; init; }
        public long?    ClearTimeMs { get; init; }
        public int      TeamScore   { get; init; }
        public List<MatchPlayer> Players { get; init; } = new();

        /// <summary>이동 궤적·코인 획득·사망 위치 (MongoDB 로 저장)</summary>
        public MatchLog Log { get; init; } = new();

        public string Nicknames => string.Join(" & ", Players.ConvertAll(p => p.Nickname));
    }

    public class MatchPlayer
    {
        public int    PlayerId { get; init; }
        public string Nickname { get; init; } = "";
        /// <summary>WS 또는 AD</summary>
        public string Keys     { get; init; } = "";
        public int    Coins    { get; init; }
        public int    Score    { get; init; }
        public int    Deaths   { get; init; }
        public int    Turns    { get; init; }
        /// <summary>저장이 끝나면 CLEAR_RANK 를 보낼 연결 (그새 나갔으면 안 보냄)</summary>
        public ClientSession? Session { get; init; }
    }

    /// <summary>판 로그. 게임 중에는 메모리에만 쌓고, 판이 끝나면 한 번에 MongoDB 로 보냅니다.</summary>
    public class MatchLog
    {
        /// <summary>이동 궤적: 캐릭터가 한 칸 나아갈 때마다 한 건 (그때 방향을 정한 사람 포함)</summary>
        public List<MoveLog>   Moves   { get; } = new();
        /// <summary>방향 입력: 받아 준 것과 거부한 것(남의 키, 너무 빠름) 모두</summary>
        public List<InputLog>  Inputs  { get; } = new();
        /// <summary>코인 획득 (ERD 의 item_pickups)</summary>
        public List<PickupLog> Pickups { get; } = new();
        /// <summary>사망 위치 (부딪힌 칸, 원인, 그때 방향을 정한 사람)</summary>
        public List<DeathLog>  Deaths  { get; } = new();
        /// <summary>시도마다 출발 위치</summary>
        public List<StartLog>  Starts  { get; } = new();

        /// <summary>조작 클라이언트가 입력을 쏟아내도 로그가 끝없이 커지지 않게 거부 기록은 이만큼만 남깁니다</summary>
        public const int MAX_REJECTED_LOGS = 200;
        public int RejectedCount { get; set; }
    }

    public record StartLog(int Attempt, int X, int Y);
    public record MoveLog(long T, int Attempt, int SteeredBy, string Dir, int X, int Y);
    /// <summary>Result : OK / FOREIGN_KEY (자기 키가 아님) / TOO_FAST (입력 개수 제한)</summary>
    public record InputLog(long T, int Attempt, int PlayerId, int Seq, string Dir, string Result);
    public record PickupLog(long T, int Attempt, int PlayerId, int ItemTypeId, string ItemCode, int Score, int X, int Y, DateTime PickedAt);
    /// <summary>Cause : WALL / OBSTACLE</summary>
    public record DeathLog(long T, int Attempt, int SteeredBy, string Cause, int X, int Y, DateTime DiedAt);
}
