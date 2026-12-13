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
    ///  26 CLEAR_RANK, 99 ERROR 는 구현하면서 추가한 것이고,
    ///  23 PLAYER_ARRIVED 는 캐릭터 하나를 같이 움직이는 방식으로 바꾸면서 없앴습니다 (종점 = 바로 클리어).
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
        public const int PLAYER_DIED    = 22;  // 캐릭터가 벽·장애물에 부딪힘 → 둘 다 재시작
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
    ///  클라 → 서버  MOVE|playerId|seq|dir           방향 입력. dir = W/A/S/D (자기 키만 받아 줌)
    ///  서버 → 클라  HELLO_OK|playerId
    ///  서버 → 클라  STATE|tick|x,y,dir,moving,nextStepTick,stepTicks,steererId|id,ack|id,ack
    ///               캐릭터 위치·방향, 다음 한 칸을 가는 틱, 지금 방향을 정한 사람,
    ///               그리고 사람마다 서버가 처리를 끝낸 마지막 seq (ack)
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
        /// <summary>한 칸 나아가는 간격 (ms)</summary>
        public int    StepMs { get; set; }
    }

    public class RoomCreate
    {
        public int  Type     { get; set; } = PacketType.ROOM_CREATE;
        public int  StageId  { get; set; }
        /// <summary>혼자 연습 : 상대를 기다리지 않고 바로 시작, W·A·S·D 모두 내 키, 기록은 저장하지 않음</summary>
        public bool Practice { get; set; }
    }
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

    /// <summary>방 안의 한 사람과 그 사람이 맡은 키</summary>
    public class PlayerSlot
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        /// <summary>"WS" (방장, 위·아래) 또는 "AD" (들어온 사람, 왼쪽·오른쪽)</summary>
        public string Keys     { get; set; } = "";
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
        /// <summary>맵 한 줄씩. 출발점 S 는 '.' 로 바꿔서 보냅니다.</summary>
        public List<string>     Rows    { get; set; } = new();
        public List<PlayerSlot> Players { get; set; } = new();
        /// <summary>캐릭터 출발 위치</summary>
        public int    StartX    { get; set; }
        public int    StartY    { get; set; }
        /// <summary>혼자 연습 판 (판 번호 0, DB·랭킹에 저장하지 않음)</summary>
        public bool   Practice  { get; set; }
        public int    Attempt   { get; set; }
        public int    TickMs    { get; set; }
        /// <summary>한 칸 나아가는 간격 (스테이지마다 다름)</summary>
        public int    StepMs    { get; set; }
        public int    StepTicks { get; set; }
        /// <summary>코인 종류별 점수 (타일 문자 → 점수). 화면 범례용입니다.</summary>
        public Dictionary<string, int> ItemScores { get; set; } = new();
    }

    public class CoinPicked
    {
        public int  Type        { get; set; } = PacketType.COIN_PICKED;
        /// <summary>코인을 먹을 때 방향을 정하고 있던 사람</summary>
        public int  PlayerId    { get; set; }
        public int  X           { get; set; }
        public int  Y           { get; set; }
        public char Tile        { get; set; }
        public int  ItemScore   { get; set; }
        /// <summary>그 사람의 이번 시도 점수</summary>
        public int  PlayerScore { get; set; }
        public int  TeamScore   { get; set; }
    }

    public class PlayerDied
    {
        public int  Type      { get; set; } = PacketType.PLAYER_DIED;
        /// <summary>부딪힐 때 방향을 정하고 있던 사람 (그 사람의 사고 횟수 +1)</summary>
        public int  SteeredBy { get; set; }
        /// <summary>WALL (벽) / OBSTACLE (장애물)</summary>
        public string Cause   { get; set; } = "";
        /// <summary>부딪힌 칸</summary>
        public int  DeathX    { get; set; }
        public int  DeathY    { get; set; }
        /// <summary>새 시도 번호 (1부터)</summary>
        public int  Attempt   { get; set; }
        /// <summary>다시 출발할 위치</summary>
        public int  StartX    { get; set; }
        public int  StartY    { get; set; }
        /// <summary>다시 배치된 코인 전체</summary>
        public List<CoinPos> Coins { get; set; } = new();
        /// <summary>이 시간 동안은 방향 입력을 받지 않습니다 (어디서 부딪혔는지 보여주는 시간)</summary>
        public int  FreezeMs  { get; set; }
        /// <summary>재시작한 서버 틱. 이보다 오래된 STATE(부딪히기 전 위치)는 늦게 와도 버립니다.</summary>
        public long Tick      { get; set; }
    }

    public class PartnerLeft   { public int Type { get; set; } = PacketType.PARTNER_LEFT;   public string Nickname { get; set; } = ""; }

    public class PlayerResult
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        /// <summary>이 사람이 방향을 정하고 있을 때 먹은 코인 (클리어한 시도)</summary>
        public int    Coins    { get; set; }
        public int    Score    { get; set; }
        /// <summary>이 사람 방향일 때 부딪힌 횟수 (판 전체)</summary>
        public int    Deaths   { get; set; }
        /// <summary>방향을 바꾼 횟수 (판 전체)</summary>
        public int    Turns    { get; set; }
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
