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
        public int    Coins    { get; init; }
        public int    Score    { get; init; }
        public int    Deaths   { get; init; }
        /// <summary>저장이 끝나면 CLEAR_RANK 를 보낼 연결 (그새 나갔으면 안 보냄)</summary>
        public ClientSession? Session { get; init; }
    }

    /// <summary>판 로그. 게임 중에는 메모리에만 쌓고, 판이 끝나면 한 번에 MongoDB 로 보냅니다.</summary>
    public class MatchLog
    {
        /// <summary>이동 궤적: 한 칸 움직일 때마다 한 건</summary>
        public List<MoveLog>   Moves   { get; } = new();
        /// <summary>코인 획득 (ERD 의 item_pickups)</summary>
        public List<PickupLog> Pickups { get; } = new();
        /// <summary>사망 위치</summary>
        public List<DeathLog>  Deaths  { get; } = new();
        /// <summary>시도마다 출발 위치</summary>
        public List<SpawnLog>  Spawns  { get; } = new();
    }

    public record SpawnLog(int Attempt, int PlayerId, int X, int Y);

    public record MoveLog(long T, int Attempt, int PlayerId, int X, int Y);
    public record PickupLog(long T, int Attempt, int PlayerId, int ItemTypeId, string ItemCode, int Score, int X, int Y, DateTime PickedAt);
    public record DeathLog(long T, int Attempt, int PlayerId, int X, int Y, DateTime DiedAt);
}
