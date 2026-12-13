using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    public enum Scene { Lobby, PickStage, Waiting, Ranking, InGame, Result, PartnerLeft }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  미로 탈출 콘솔 클라이언트 (중간과제 TestClient 를 고쳐 만든 것)
    ///
    ///  화면 : 닉네임 → 로비 → 대기실 → 인게임 → 결과 → 로비
    ///         (게임 중 상대가 나가면 상대 이탈 안내 → 로비)
    ///
    ///  실행 : MazeClient [서버IP]   (생략하면 127.0.0.1)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static partial class Program
    {
        private static Connection _net = null!;

        private static Scene  _scene = Scene.Lobby;
        private static bool   _running = true;

        // ── 내 정보 (NICKNAME_OK) ──
        private static int    _myId;
        private static string _myNick = "";
        private static List<StageInfo> _stages = new();

        // ── 로비 ──
        /// <summary>스테이지 고르기 화면에서 고른 다음 할 일</summary>
        private enum PickFor { Room, Ranking, Practice }
        private static PickFor _pickFor;
        private static string _notice = "";
        private static DateTime _noticeUntil;

        // ── 대기실 ──
        private static string _roomCode  = "";
        private static string _roomStage = "";
        private static List<string> _roomMembers = new();

        // ── 랭킹 ──
        private static Ranking? _ranking;

        public static async Task Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            // 윈도우 콘솔은 입력 코드 페이지를 UTF-8(65001)로 바꾸면 한글 입력이 \0 으로 들어옵니다.
            // 윈도우는 기본 코드 페이지로도 한글을 제대로 읽으므로 맥·리눅스에서만 바꿉니다.
            if (!OperatingSystem.IsWindows()) Console.InputEncoding = Encoding.UTF8;
            try { Console.Title = "미로 탈출 클라이언트"; } catch { }

            Console.WriteLine("==============================================");
            Console.WriteLine("   7team 2인 협동 미로 탈출 - 클라이언트");
            Console.WriteLine("==============================================");
            Console.WriteLine();

            StudentConfig.Verify();

            string host = args.Length > 0 ? args[0] : "127.0.0.1";
            _net = new Connection(host);

            // ── 접속 ──
            while (!await _net.ConnectAsync())
            {
                Console.WriteLine($"  서버({host}:{StudentConfig.TcpPort})에 접속할 수 없습니다.");
                Console.Write("  엔터 = 다시 시도, Q 엔터 = 종료 : ");
                if ((Console.ReadLine() ?? "").Trim().ToUpperInvariant() == "Q") return;
            }

            // ── 닉네임 ──
            if (!AskNickname()) return;

            _net.StartUdp(_myId, _udpToken);

            Console.CursorVisible = false;
            Screen.Invalidate();

            // ── 메인 루프 ──
            //   키를 "기다리지" 않고 "있으면 꺼내는" 방식이라 그 사이에 받은 패킷과 화면을 계속 갱신합니다.
            while (_running)
            {
                DrainNetwork();
                HandleKeys();
                Render();

                if (!_net.TcpConnected)
                {
                    Console.CursorVisible = true;
                    Console.Clear();
                    Console.WriteLine("서버와 연결이 끊겼습니다. 엔터를 누르면 종료합니다.");
                    Console.ReadLine();
                    return;
                }

                Thread.Sleep(15);
            }

            _net.Close();
            Console.CursorVisible = true;
            Console.Clear();
            Console.WriteLine("종료했습니다.");
        }

        private static string _udpToken = "";

        // ═══════════════════════════════════════
        // 닉네임 화면
        // ═══════════════════════════════════════
        private static bool AskNickname()
        {
            while (true)
            {
                Console.WriteLine();
                Console.Write($"  닉네임 ({NicknameRule}) : ");
                string nick = (Console.ReadLine() ?? "").Trim();

                _net.Send(new NicknameReq { Nickname = nick });

                // 답이 올 때까지 기다립니다 (최대 5초)
                DateTime until = DateTime.Now.AddSeconds(5);
                JObject? reply = null;
                while (reply == null && DateTime.Now < until && _net.TcpConnected)
                {
                    if (_net.TcpInbox.TryDequeue(out JObject? p))
                    {
                        int type = p.Value<int>("Type");
                        if (type == PacketType.NICKNAME_OK || type == PacketType.NICKNAME_FAIL) reply = p;
                    }
                    else Thread.Sleep(10);
                }

                if (reply == null)
                {
                    Console.WriteLine("  서버가 답하지 않습니다.");
                    if (!_net.TcpConnected) return false;
                    continue;
                }

                if (reply.Value<int>("Type") == PacketType.NICKNAME_OK)
                {
                    var ok = reply.ToObject<NicknameOk>()!;
                    _myId     = ok.PlayerId;
                    _myNick   = ok.Nickname;
                    _udpToken = ok.UdpToken;
                    _stages   = ok.Stages;
                    return true;
                }

                string reason = reply.ToObject<NicknameFail>()!.Reason;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine(reason == FailReason.DUPLICATE
                    ? "  지금 접속 중인 사람이 쓰는 닉네임입니다. 다른 닉네임을 입력하세요."
                    : $"  닉네임은 {NicknameRule} 이어야 합니다.");
                Console.ResetColor();
            }
        }

        private const string NicknameRule = "2~12자, 한글·영문·숫자·_";

        // ═══════════════════════════════════════
        // 받은 패킷 처리 (메인 스레드)
        // ═══════════════════════════════════════
        private static void DrainNetwork()
        {
            while (_net.TcpInbox.TryDequeue(out JObject? p))
            {
                try { HandleTcp(p); }
                catch (Exception ex) { ShowNotice($"패킷 처리 오류 : {ex.Message}"); }
            }

            while (_net.UdpInbox.TryDequeue(out string? msg))
                HandleUdp(msg);
        }

        private static void HandleTcp(JObject p)
        {
            int type = p.Value<int>("Type");
            switch (type)
            {
                case PacketType.ROOM_CREATED:
                {
                    var r = p.ToObject<RoomCreated>()!;
                    _roomCode    = r.RoomCode;
                    _roomStage   = r.StageName;
                    _roomMembers = new List<string> { _myNick };
                    ChangeScene(Scene.Waiting);
                    break;
                }

                case PacketType.ROOM_JOINED:
                {
                    var r = p.ToObject<RoomJoined>()!;
                    _roomCode    = r.RoomCode;
                    _roomStage   = r.StageName;
                    _roomMembers = r.Nicknames;
                    ChangeScene(Scene.Waiting);
                    break;
                }

                case PacketType.ROOM_JOIN_FAIL:
                {
                    string reason = p.ToObject<RoomJoinFail>()!.Reason switch
                    {
                        FailReason.NOT_FOUND => "없는 입장 코드입니다",
                        FailReason.FULL      => "이미 2명이 있는 방입니다",
                        FailReason.PLAYING   => "이미 게임 중인 방입니다",
                        var other            => other,
                    };
                    ShowNotice("입장 실패 : " + reason);
                    break;
                }

                case PacketType.RANKING:
                    _ranking = p.ToObject<Ranking>()!;
                    if (_scene == Scene.Lobby || _scene == Scene.PickStage) ChangeScene(Scene.Ranking);
                    break;

                case PacketType.ERROR:
                    ShowNotice(p.ToObject<ErrorPacket>()!.Message);
                    break;

                default:
                    HandleGameTcp(type, p);
                    break;
            }
        }

        static partial void HandleGameTcp(int type, JObject p);
        static partial void HandleUdpGame(string msg);

        private static void HandleUdp(string msg) => HandleUdpGame(msg);

        private static void ChangeScene(Scene scene)
        {
            _scene = scene;
            Screen.Invalidate();
        }

        private static void ShowNotice(string msg, int seconds = 4)
        {
            _notice = msg;
            _noticeUntil = DateTime.Now.AddSeconds(seconds);
        }

        // ═══════════════════════════════════════
        // 키 입력
        //
        //   KeyChar 가 아니라 Key 로 판정합니다.
        //   한글 입력 상태에서는 KeyChar 에 'W' 가 아니라 'ㅈ' 이 들어오기 때문입니다.
        // ═══════════════════════════════════════
        private static void HandleKeys()
        {
            while (Console.KeyAvailable)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);

                switch (_scene)
                {
                    case Scene.Lobby:     LobbyKey(key);     break;
                    case Scene.PickStage: PickStageKey(key); break;
                    case Scene.Waiting:   WaitingKey(key);   break;
                    case Scene.Ranking:
                        if (key.Key is ConsoleKey.Escape or ConsoleKey.Enter or ConsoleKey.Q) ChangeScene(Scene.Lobby);
                        break;
                    default:
                        GameKey(key);
                        break;
                }

                if (!_running) return;
            }

            GameKeysDone();
        }

        static partial void GameKey(ConsoleKeyInfo key);
        static partial void GameKeysDone();

        private static int? DigitOf(ConsoleKey k)
        {
            if (k >= ConsoleKey.D1 && k <= ConsoleKey.D9) return k - ConsoleKey.D0;
            if (k >= ConsoleKey.NumPad1 && k <= ConsoleKey.NumPad9) return k - ConsoleKey.NumPad0;
            return null;
        }

        private static void LobbyKey(ConsoleKeyInfo key)
        {
            switch (DigitOf(key.Key))
            {
                case 1:
                    _pickFor = PickFor.Room;
                    ChangeScene(Scene.PickStage);
                    return;
                case 2:
                {
                    string code = ReadLineScreen("입장 코드 6자리를 입력하고 엔터 (그냥 엔터면 취소)");
                    if (code.Length > 0) _net.Send(new RoomJoin { RoomCode = code });
                    return;
                }
                case 3:
                    _pickFor = PickFor.Ranking;
                    ChangeScene(Scene.PickStage);
                    return;
                case 4:
                    _pickFor = PickFor.Practice;
                    ChangeScene(Scene.PickStage);
                    return;
            }

            if (key.Key == ConsoleKey.Q) _running = false;
        }

        private static void PickStageKey(ConsoleKeyInfo key)
        {
            if (key.Key is ConsoleKey.Escape or ConsoleKey.Q) { ChangeScene(Scene.Lobby); return; }

            int? n = DigitOf(key.Key);
            if (n == null || n > _stages.Count) return;

            int stageId = _stages[n.Value - 1].Id;
            switch (_pickFor)
            {
                case PickFor.Ranking:  _net.Send(new RankingReq { StageId = stageId });                  break;
                case PickFor.Room:     _net.Send(new RoomCreate { StageId = stageId });                  break;
                case PickFor.Practice: _net.Send(new RoomCreate { StageId = stageId, Practice = true }); break;
            }

            ChangeScene(Scene.Lobby);
        }

        private static void WaitingKey(ConsoleKeyInfo key)
        {
            if (key.Key is ConsoleKey.Escape or ConsoleKey.Q)
            {
                _net.Send(new RoomLeave());
                ChangeScene(Scene.Lobby);
                ShowNotice("방에서 나왔습니다");
            }
        }

        /// <summary>한 줄 입력. 입력하는 동안은 화면을 다시 그리지 않습니다 (안 그러면 타이핑한 글자가 지워짐).</summary>
        private static string ReadLineScreen(string prompt)
        {
            Console.CursorVisible = true;
            Console.Clear();
            Console.WriteLine();
            Console.WriteLine("  " + prompt);
            Console.WriteLine();
            Console.Write("  > ");
            string line = (Console.ReadLine() ?? "").Trim();
            Console.CursorVisible = false;
            Screen.Invalidate();
            return line;
        }

        // ═══════════════════════════════════════
        // 화면
        // ═══════════════════════════════════════
        private static void Render()
        {
            var f = new Frame();
            f.Line($"  미로 탈출  |  {_myNick} (ID {_myId})  |  서버 {_net.Host}  TCP {StudentConfig.TcpPort} · UDP {StudentConfig.UdpPort}" +
                   (_net.UdpReady ? "" : "  (UDP 연결 중...)"), ConsoleColor.DarkCyan);
            f.Line();

            switch (_scene)
            {
                case Scene.Lobby:     RenderLobby(f);     break;
                case Scene.PickStage: RenderPickStage(f); break;
                case Scene.Waiting:   RenderWaiting(f);   break;
                case Scene.Ranking:   RenderRanking(f);   break;
                default:              RenderGame(f);      break;
            }

            f.Line();
            if (_notice.Length > 0 && DateTime.Now < _noticeUntil) f.Line("  " + _notice, ConsoleColor.Yellow);
            else f.Line();
            if (_net.UdpError.Length > 0) f.Line("  [UDP] " + _net.UdpError, ConsoleColor.Red);

            Screen.Present(f);
        }

        static partial void RenderGameScene(Frame f);

        private static void RenderGame(Frame f) => RenderGameScene(f);

        private static void RenderLobby(Frame f)
        {
            f.Line("  [ 로비 ]", ConsoleColor.White);
            f.Line();
            f.Line("  1  방 만들기 (스테이지 선택)");
            f.Line("  2  입장 코드로 들어가기");
            f.Line("  3  스테이지 랭킹 보기");
            f.Line("  4  혼자 연습 (W·A·S·D 모두 내 키, 랭킹·DB 에 저장 안 함)");
            f.Line("  Q  종료");
            f.Line();
            f.Line("  [ 게임 방법 ]", ConsoleColor.DarkGray);
            f.Line("  두 사람이 캐릭터 하나를 같이 움직입니다. 방장은 W·S(위·아래), 들어온 사람은 A·D(왼쪽·오른쪽).", ConsoleColor.DarkGray);
            f.Line("  한번 출발하면 멈추지 않습니다. 벽이나 장애물에 부딪히기 전에 방향을 바꿔 주세요.", ConsoleColor.DarkGray);
            f.Line("  부딪히면 둘 다 처음부터. 코인을 모으며 종점까지 가면 클리어!", ConsoleColor.DarkGray);
        }

        private static void RenderPickStage(Frame f)
        {
            f.Line(_pickFor switch
            {
                PickFor.Ranking  => "  [ 랭킹을 볼 스테이지 ]",
                PickFor.Practice => "  [ 혼자 연습할 스테이지 ]  (W·A·S·D 모두 내 키, 기록은 저장 안 함)",
                _                => "  [ 방을 만들 스테이지 ]",
            }, ConsoleColor.White);
            f.Line();
            for (int i = 0; i < _stages.Count; i++)
                f.Line($"  {i + 1}  {Screen.Pad(_stages[i].Name, 10)}  {_stages[i].Width}x{_stages[i].Height}  " +
                       $"한 칸 {_stages[i].StepMs / 1000.0:F2}초");
            f.Line();
            f.Line("  번호를 누르세요.  Esc 뒤로", ConsoleColor.DarkGray);
        }

        private static void RenderWaiting(Frame f)
        {
            f.Line("  [ 대기실 ]", ConsoleColor.White);
            f.Line();
            var code = f.NewLine();
            code.Add(("  입장 코드 :  ", ConsoleColor.Gray));
            code.Add((_roomCode, ConsoleColor.Yellow));
            code.Add(("   ← 상대에게 알려 주세요", ConsoleColor.DarkGray));
            f.Line($"  스테이지   :  {_roomStage}");
            f.Line($"  인원       :  {string.Join(", ", _roomMembers)}  ({_roomMembers.Count}/2)");
            f.Line();
            // 서버 규칙과 같습니다 : 먼저 있던 사람(방장) = W·S, 들어온 사람 = A·D
            for (int i = 0; i < _roomMembers.Count; i++)
                f.Line($"  {Screen.Pad(_roomMembers[i], 12)} → {MazeRules.KeysName(MazeRules.KeysFor(i))}",
                       _roomMembers[i] == _myNick ? ConsoleColor.Green : ConsoleColor.Cyan);
            f.Line();
            f.Line(_roomMembers.Count < 2 ? "  상대가 들어오면 바로 시작합니다..." : "  2명이 모였습니다. 곧 시작합니다...", ConsoleColor.Green);
            f.Line();
            f.Line("  Esc  방에서 나가기", ConsoleColor.DarkGray);
        }

        private static void RenderRanking(Frame f)
        {
            Ranking? r = _ranking;
            string source = r?.Source switch
            {
                "redis" => "Redis Sorted Set",
                "mysql" => "MySQL (Redis 연결 없음)",
                _       => "DB 연결 없음",
            };
            f.Line($"  [ 랭킹 - {r?.StageName} TOP 10 ]   읽은 곳 : {source}", ConsoleColor.White);
            f.Line();
            RenderRankTable(f, r?.Entries ?? new List<RankEntry>(), highlightMatchId: 0);
            f.Line();
            f.Line("  Esc  로비로", ConsoleColor.DarkGray);
        }

        private static void RenderRankTable(Frame f, List<RankEntry> entries, long highlightMatchId)
        {
            if (entries.Count == 0)
            {
                f.Line("  아직 클리어한 팀이 없습니다.", ConsoleColor.DarkGray);
                return;
            }

            f.Line("  순위  팀                          점수     시간      시도", ConsoleColor.DarkGray);
            foreach (RankEntry e in entries)
            {
                string line = $"  {e.Rank,3}   {Screen.Pad(e.Nicknames, 26)}  {e.TeamScore,5}   {FormatTime(e.ClearTimeMs),8}   {e.Attempts,4}";
                f.Line(line, e.MatchId == highlightMatchId ? ConsoleColor.Yellow : ConsoleColor.Gray);
            }
        }

        private static string FormatTime(long ms) => $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000 / 100}";
    }
}
