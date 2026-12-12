using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  통신 규약 — 서버와 클라이언트가 같이 씁니다
    ///
    ///  TCP : [본문 길이 4바이트][JSON 본문]  (놓치면 안 되는 것)
    ///  UDP : '|' 로 나눈 문자열             (자주 오고 다음 값으로 덮어쓰는 것)
    ///
    ///  번호는 기획서(docs/GAME_PLAN.md)의 통신 규약 표와 같습니다.
    ///  26 CLEAR_RANK, 99 ERROR 는 구현하면서 추가한 것입니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class PacketType
    {
        public const int NICKNAME_REQ   = 1;   // 클라 → 서버
        public const int NICKNAME_OK    = 2;   // 서버 → 클라
        public const int NICKNAME_FAIL  = 3;   // 서버 → 클라

        public const int ROOM_CREATE    = 10;  // 클라 → 서버
        public const int ROOM_CREATED   = 11;  // 서버 → 클라
        public const int ROOM_JOIN      = 12;  // 클라 → 서버
        public const int ROOM_JOINED    = 13;  // 서버 → 클라
        public const int ROOM_JOIN_FAIL = 14;  // 서버 → 클라
        public const int ROOM_LEAVE     = 15;  // 클라 → 서버

        public const int GAME_START     = 20;  // 서버 → 클라
        public const int COIN_PICKED    = 21;
        public const int PLAYER_DIED    = 22;
        public const int PLAYER_ARRIVED = 23;
        public const int STAGE_CLEAR    = 24;
        public const int PARTNER_LEFT   = 25;
        public const int CLEAR_RANK     = 26;  // (추가) 저장 큐가 DB 저장을 끝낸 뒤 보내는 이번 판 순위

        public const int RANKING_REQ    = 30;  // 클라 → 서버
        public const int RANKING        = 31;  // 서버 → 클라

        public const int ERROR          = 99;  // (추가) 순서가 맞지 않는 요청 등
    }

    /// <summary>
    /// UDP 문자열 머리말
    ///
    ///  클라 → 서버  HELLO|playerId|udpToken        UDP 주소 등록 (토큰이 맞아야 함)
    ///  클라 → 서버  MOVE|playerId|seq|dir           dir = W/A/S/D
    ///  서버 → 클라  HELLO_OK|playerId
    ///  서버 → 클라  STATE|tick|id,x,y,ack|id,x,y,ack ack = 서버가 처리를 끝낸 마지막 seq
    /// </summary>
    public static class UdpTag
    {
        public const string HELLO    = "HELLO";
        public const string HELLO_OK = "HELLO_OK";
        public const string MOVE     = "MOVE";
        public const string STATE    = "STATE";
    }

    public static class FailReason
    {
        public const string DUPLICATE = "DUPLICATE";
        public const string INVALID   = "INVALID";
        public const string NOT_FOUND = "NOT_FOUND";
        public const string FULL      = "FULL";
        public const string PLAYING   = "PLAYING";
    }

    // ═══════════════════════════════════════
    // 패킷 본문
    // ═══════════════════════════════════════

    public class NicknameReq   { public int Type { get; set; } = PacketType.NICKNAME_REQ;  public string Nickname { get; set; } = ""; }
    public class NicknameFail  { public int Type { get; set; } = PacketType.NICKNAME_FAIL; public string Reason { get; set; } = ""; }

    public class NicknameOk
    {
        public int    Type     { get; set; } = PacketType.NICKNAME_OK;
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        /// <summary>UDP HELLO 에 같이 보내야 하는 비밀 값. 남의 playerId 로 UDP 주소를 등록하는 것을 막습니다.</summary>
        public string UdpToken { get; set; } = "";
        public List<StageInfo> Stages { get; set; } = new();
    }

    public class StageInfo
    {
        public int    Id     { get; set; }
        public string Name   { get; set; } = "";
        public int    Width  { get; set; }
        public int    Height { get; set; }
    }

    public class RoomCreate    { public int Type { get; set; } = PacketType.ROOM_CREATE;    public int StageId { get; set; } }
    public class RoomJoin      { public int Type { get; set; } = PacketType.ROOM_JOIN;      public string RoomCode { get; set; } = ""; }
    public class RoomJoinFail  { public int Type { get; set; } = PacketType.ROOM_JOIN_FAIL; public string Reason { get; set; } = ""; }
    public class RoomLeave     { public int Type { get; set; } = PacketType.ROOM_LEAVE; }

    public class RoomCreated
    {
        public int    Type      { get; set; } = PacketType.ROOM_CREATED;
        public string RoomCode  { get; set; } = "";
        public int    StageId   { get; set; }
        public string StageName { get; set; } = "";
    }

    public class RoomJoined
    {
        public int          Type      { get; set; } = PacketType.ROOM_JOINED;
        public string       RoomCode  { get; set; } = "";
        public int          StageId   { get; set; }
        public string       StageName { get; set; } = "";
        public List<string> Nicknames { get; set; } = new();
    }

    public class PlayerPos
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public int    X        { get; set; }
        public int    Y        { get; set; }
    }

    public class CoinPos
    {
        public int  X    { get; set; }
        public int  Y    { get; set; }
        public char Tile { get; set; }
    }

    public class GameStart
    {
        public int    Type      { get; set; } = PacketType.GAME_START;
        public long   MatchId   { get; set; }
        public int    StageId   { get; set; }
        public string StageName { get; set; } = "";
        public int    Width     { get; set; }
        public int    Height    { get; set; }
        /// <summary>맵 한 줄씩. 출발점 후보 S 는 '.' 로 바꿔서 보냅니다.</summary>
        public List<string>    Rows    { get; set; } = new();
        public List<PlayerPos> Players { get; set; } = new();
        public int    Attempt        { get; set; }
        public int    TickMs         { get; set; }
        public int    MoveIntervalMs { get; set; }
        /// <summary>코인 종류별 점수 (타일 문자 → 점수). 화면 범례용입니다.</summary>
        public Dictionary<string, int> ItemScores { get; set; } = new();
    }

    public class CoinPicked
    {
        public int  Type        { get; set; } = PacketType.COIN_PICKED;
        public int  PlayerId    { get; set; }
        public int  X           { get; set; }
        public int  Y           { get; set; }
        public char Tile        { get; set; }
        public int  ItemScore   { get; set; }
        /// <summary>먹은 사람의 이번 시도 점수</summary>
        public int  PlayerScore { get; set; }
        public int  TeamScore   { get; set; }
    }

    public class PlayerDied
    {
        public int             Type           { get; set; } = PacketType.PLAYER_DIED;
        public List<int>       DeadPlayerIds  { get; set; } = new();
        public List<PlayerPos> DeathPositions { get; set; } = new();
        /// <summary>새 시도 번호 (1부터)</summary>
        public int             Attempt        { get; set; }
        /// <summary>새 출발 위치</summary>
        public List<PlayerPos> Positions      { get; set; } = new();
        /// <summary>다시 배치된 코인 전체</summary>
        public List<CoinPos>   Coins          { get; set; } = new();
        /// <summary>이 시간 동안은 이동 입력을 받지 않습니다 (누가 죽었는지 보여주는 시간)</summary>
        public int             FreezeMs       { get; set; }
    }

    public class PlayerArrived { public int Type { get; set; } = PacketType.PLAYER_ARRIVED; public int PlayerId { get; set; } }
    public class PartnerLeft   { public int Type { get; set; } = PacketType.PARTNER_LEFT;   public string Nickname { get; set; } = ""; }

    public class PlayerResult
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public int    Coins    { get; set; }
        public int    Score    { get; set; }
        public int    Deaths   { get; set; }
    }

    public class StageClear
    {
        public int    Type        { get; set; } = PacketType.STAGE_CLEAR;
        public long   MatchId     { get; set; }
        public int    StageId     { get; set; }
        public string StageName   { get; set; } = "";
        public int    TeamScore   { get; set; }
        public long   ClearTimeMs { get; set; }
        public int    Attempts    { get; set; }
        public List<PlayerResult> Players { get; set; } = new();
        /// <summary>0 = 아직 계산 중. 저장이 끝나면 CLEAR_RANK 로 따로 옵니다.</summary>
        public int    Rank        { get; set; }
    }

    public class RankEntry
    {
        public int    Rank        { get; set; }
        public long   MatchId     { get; set; }
        public string Nicknames   { get; set; } = "";
        public int    TeamScore   { get; set; }
        public long   ClearTimeMs { get; set; }
        public int    Attempts    { get; set; }
    }

    public class ClearRank
    {
        public int    Type        { get; set; } = PacketType.CLEAR_RANK;
        public long   MatchId     { get; set; }
        public int    StageId     { get; set; }
        /// <summary>0 이면 순위를 구하지 못한 것 (DB 연결 없음 등)</summary>
        public int    Rank        { get; set; }
        public long   TotalRanked { get; set; }
        public bool   Saved       { get; set; }
        public string Message     { get; set; } = "";
        public List<RankEntry> Top { get; set; } = new();
    }

    public class RankingReq { public int Type { get; set; } = PacketType.RANKING_REQ; public int StageId { get; set; } }

    public class Ranking
    {
        public int    Type      { get; set; } = PacketType.RANKING;
        public int    StageId   { get; set; }
        public string StageName { get; set; } = "";
        /// <summary>어디서 읽었는지 (redis / mysql / none)</summary>
        public string Source    { get; set; } = "";
        public List<RankEntry> Entries { get; set; } = new();
    }

    public class ErrorPacket { public int Type { get; set; } = PacketType.ERROR; public string Message { get; set; } = ""; }
}
