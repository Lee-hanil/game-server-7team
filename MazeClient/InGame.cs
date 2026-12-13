using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    /// <summary>
    /// 인게임 화면 (GAME_START 부터 클리어 / 상대 이탈까지)
    ///
    /// 두 사람이 캐릭터 하나를 같이 움직입니다. 나는 내 키(W·S 또는 A·D)로 방향만 바꾸고,
    /// 캐릭터는 서버가 정한 간격으로 멈추지 않고 나아갑니다.
    /// </summary>
    public static partial class Program
    {
        private static long     _matchId;
        private static string   _stageName = "";
        private static MazeGrid _grid = null!;
        private static int      _attempt;
        private static int      _stepMs, _stepTicks;
        private static int      _startX, _startY;
        private static readonly Stopwatch _elapsed = new();
        private static Dictionary<string, int> _itemScores = new();

        // ── 사람과 키 ──
        private static string _myKeys = "";
        private static int    _partnerId;
        private static string _partnerNick = "";
        private static string _partnerKeys = "";
        /// <summary>혼자 연습 판 (상대 없음, 저장 안 함)</summary>
        private static bool   _practice;

        // ── 캐릭터 (서버 상태 · 예측 · 보간) ──
        private static readonly ServerClock  _clock = new();
        private static readonly Predictor    _predictor = new();
        private static readonly Interpolator _view = new();
        /// <summary>P 키 : 예측 끄기 (서버 상태를 보간해서만 그림)</summary>
        private static bool _predOn = true;
        /// <summary>I 키 : 보간 끄기 (받은 칸을 그대로 그림)</summary>
        private static bool _interpOn = true;
        /// <summary>지금 방향을 정한 사람 (서버가 알려 준 값)</summary>
        private static int  _steererId;

        /// <summary>최근 사건 몇 줄 (코인, 부딪힘 등)</summary>
        private static readonly List<string> _events = new();

        // ── 방향 입력 ──
        private static int  _seq;
        private static long _lastForeignNoticeMs = -100000;

        // ── 서버 위치 동기화 ──
        private static long _lastStateTick = -1;
        private static int  _myAck;
        private static long _lastCorrectionMs = -100000;
        private static int  _stateReceived, _stateDroppedOld;

        // ── 점수·상태 (서버가 알려 준 값만 씀) ──
        private static int  _myScore, _partnerScore, _teamScore;
        /// <summary>재시작 대기가 끝나는 시각 (경과 시간 기준 ms)</summary>
        private static long _frozenUntilMs;
        private static (int X, int Y)? _crashMark;
        private static string _crashText = "";

        // ── 결과 ──
        private static StageClear? _clear;
        /// <summary>판 저장이 끝난 뒤 서버가 따로 보내 주는 순위 (저장 큐가 처리하므로 조금 늦게 옵니다)</summary>
        private static ClearRank?  _clearRank;
        private static string _leftNick = "";

        private static long NowMs => (long)_elapsed.Elapsed.TotalMilliseconds;

        static partial void HandleGameTcp(int type, JObject p)
        {
            switch (type)
            {
                case PacketType.GAME_START:   OnGameStart(p.ToObject<GameStart>()!);     break;
                case PacketType.COIN_PICKED:  OnCoinPicked(p.ToObject<CoinPicked>()!);   break;
                case PacketType.PLAYER_DIED:  OnCrash(p.ToObject<PlayerDied>()!);        break;
                case PacketType.STAGE_CLEAR:  OnStageClear(p.ToObject<StageClear>()!);   break;
                case PacketType.PARTNER_LEFT: OnPartnerLeft(p.ToObject<PartnerLeft>()!); break;
                case PacketType.CLEAR_RANK:
                    ClearRank r = p.ToObject<ClearRank>()!;
                    if (r.MatchId == _matchId) _clearRank = r;
                    break;
            }
        }

        private static string NameOf(int playerId) =>
            playerId == _myId ? "나" : playerId == _partnerId ? _partnerNick : "?";

        private static void OnGameStart(GameStart g)
        {
            _matchId    = g.MatchId;
            _stageName  = g.StageName;
            _grid       = new MazeGrid(g.Rows);
            _attempt    = g.Attempt;
            _itemScores = g.ItemScores;
            _stepMs     = g.StepMs;
            _stepTicks  = g.StepTicks;
            _startX     = g.StartX;
            _startY     = g.StartY;
            _practice   = g.Practice;

            // 지난 판의 상대 정보가 남지 않게 비웁니다 (연습 판에는 상대가 없음)
            _partnerId = 0; _partnerNick = ""; _partnerKeys = "";
            foreach (PlayerSlot s in g.Players)
            {
                if (s.PlayerId == _myId) _myKeys = s.Keys;
                else { _partnerId = s.PlayerId; _partnerNick = s.Nickname; _partnerKeys = s.Keys; }
            }

            _clock.Reset(g.TickMs);
            _predictor.Reset(_grid, g.StartX, g.StartY, g.StepTicks);
            _predictor.ResetCorrections();
            _view.Reset(g.StartX, g.StartY, g.StepTicks);

            _events.Clear();
            _lastStateTick = -1;
            _stateReceived = _stateDroppedOld = 0;
            _steererId = 0;
            _myScore = _partnerScore = _teamScore = 0;
            _frozenUntilMs = 0;
            _crashMark = null;
            _clear = null;
            _clearRank = null;
            _elapsed.Restart();

            if (_practice)
            {
                AddEvent("혼자 연습 시작! 이번 판은 랭킹·DB 에 저장하지 않습니다");
                AddEvent($"내 키는 {MazeRules.KeysName(_myKeys)}");
            }
            else
            {
                AddEvent($"게임 시작! 상대 : {_partnerNick}");
                AddEvent($"내 키는 {MazeRules.KeysName(_myKeys)}, {_partnerNick} 키는 {MazeRules.KeysName(_partnerKeys)}");
            }
            ChangeScene(Scene.InGame);
        }

        private static void OnCoinPicked(CoinPicked c)
        {
            if (_scene != Scene.InGame) return;
            _grid[c.X, c.Y] = Tile.Empty;
            if (c.PlayerId == _myId) _myScore = c.PlayerScore; else _partnerScore = c.PlayerScore;
            _teamScore = c.TeamScore;
            AddEvent($"{(c.Tile == Tile.Gem ? "보석" : "코인")} +{c.ItemScore}  ({NameOf(c.PlayerId)} 방향)  팀 {c.TeamScore}점");
        }

        private static void OnCrash(PlayerDied d)
        {
            if (_scene != Scene.InGame) return;

            // 코인 다시 배치: 아이템 칸을 모두 지우고 서버가 보낸 목록대로 다시 놓습니다
            for (int y = 0; y < _grid.Height; y++)
                for (int x = 0; x < _grid.Width; x++)
                    if (Tile.IsItem(_grid[x, y])) _grid[x, y] = Tile.Empty;
            foreach (CoinPos c in d.Coins) _grid[c.X, c.Y] = c.Tile;

            // 출발점으로. 확인 안 된 입력도 버립니다.
            _startX = d.StartX; _startY = d.StartY;
            _predictor.Reset(_grid, d.StartX, d.StartY, _stepTicks);
            _view.Reset(d.StartX, d.StartY, _stepTicks);
            _steererId = 0;
            // UDP 는 TCP 보다 늦게 올 수 있습니다 (L 키 인공 지연이면 더). 부딪히기 전 STATE 가 지금 와도 버립니다.
            _lastStateTick = Math.Max(_lastStateTick, d.Tick - 1);

            _attempt = d.Attempt;
            _myScore = _partnerScore = _teamScore = 0;
            _frozenUntilMs = NowMs + d.FreezeMs;
            _crashMark = (d.DeathX, d.DeathY);
            _crashText = $"{(d.Cause == "WALL" ? "벽" : "장애물")}에 부딪힘! ({NameOf(d.SteeredBy)} 방향)";
            AddEvent($"{_crashText}  둘 다 처음부터 (시도 {d.Attempt})");
        }

        private static void OnStageClear(StageClear c)
        {
            _clear = c;
            ChangeScene(Scene.Result);
        }

        private static void OnPartnerLeft(PartnerLeft p)
        {
            if (_scene != Scene.InGame) return;
            _leftNick = p.Nickname;
            ChangeScene(Scene.PartnerLeft);
        }

        private static void AddEvent(string msg)
        {
            _events.Add($"[{_elapsed.Elapsed:mm\\:ss}] {msg}");
            while (_events.Count > 4) _events.RemoveAt(0);
        }

        // ═══════════════════════════════════════
        // 키
        // ═══════════════════════════════════════
        static partial void GameKey(ConsoleKeyInfo key)
        {
            if (_scene is Scene.Result or Scene.PartnerLeft)
            {
                if (key.Key is ConsoleKey.Enter or ConsoleKey.Escape) ChangeScene(Scene.Lobby);
                return;
            }
            if (_scene != Scene.InGame) return;

            string? dir = key.Key switch
            {
                ConsoleKey.W or ConsoleKey.UpArrow    => "W",
                ConsoleKey.S or ConsoleKey.DownArrow  => "S",
                ConsoleKey.A or ConsoleKey.LeftArrow  => "A",
                ConsoleKey.D or ConsoleKey.RightArrow => "D",
                _ => null,
            };
            if (dir != null) { TryTurn(dir); return; }

            switch (key.Key)
            {
                case ConsoleKey.H:
                    SpeedHackTest();
                    break;

                case ConsoleKey.L:
                    _net.LagMs = _net.LagMs switch { 0 => 100, 100 => 200, _ => 0 };
                    AddEvent($"[시연] 인공 지연 {_net.LagMs}ms (UDP 왕복)");
                    break;

                case ConsoleKey.P:
                    _predOn = !_predOn;
                    AddEvent(_predOn ? "[시연] 예측 켬 (내 입력이 바로 보임)" : "[시연] 예측 끔 (서버 답을 기다렸다 그림)");
                    break;

                case ConsoleKey.I:
                    _interpOn = !_interpOn;
                    AddEvent(_interpOn ? "[시연] 보간 켬 (칸 사이를 부드럽게)" : "[시연] 보간 끔 (받은 칸 그대로)");
                    break;

                case ConsoleKey.Escape:
                case ConsoleKey.Q:
                    _net.Send(new RoomLeave());
                    ChangeScene(Scene.Lobby);
                    ShowNotice("게임에서 나왔습니다");
                    break;
            }
        }

        static partial void GameKeysDone() { }

        /// <summary>방향 키 하나. 내 키가 아니면 보내지 않고, 이미 그 방향이면 다시 보내지 않습니다.</summary>
        private static void TryTurn(string dir)
        {
            long now = NowMs;
            if (now < _frozenUntilMs) return;

            if (!_myKeys.Contains(dir))
            {
                if (now - _lastForeignNoticeMs > 1500)
                {
                    _lastForeignNoticeMs = now;
                    AddEvent($"'{dir}' 는 {_partnerNick} 담당입니다. 내 키는 {MazeRules.KeysName(_myKeys)}");
                }
                return;
            }

            // 키를 꾹 누르면 OS 키 반복으로 같은 키가 계속 들어옵니다. 방향이 그대로면 보낼 필요가 없습니다.
            var cur = _predictor.Predict(_clock.Now(now));
            if (cur.Moving && cur.Dir == dir) return;

            SendTurn(dir);
        }

        private static void SendTurn(string dir)
        {
            if (!_net.UdpReady) return;
            _seq++;
            _net.SendUdp($"{UdpTag.MOVE}|{_myId}|{_seq}|{dir}");

            // 서버 답을 기다리지 않고 바로 방향을 바꿔 그립니다 (클라 예측)
            _predictor.AddLocal(_seq, dir, _clock.Now(NowMs));
        }

        /// <summary>
        /// [치팅 방어 시연] 조작된 클라이언트처럼 상대 키로 방향 입력을 마구 보냅니다.
        /// 서버는 자기 키가 아닌 입력과 너무 빠른 입력을 거부하고, 이 클라이언트는 예측했던 방향을 서버 위치로 되돌립니다.
        /// </summary>
        private static void SpeedHackTest()
        {
            if (_practice)
            {
                // 연습 판에는 상대 키가 없어서 남의 키 거부를 보여 줄 수 없습니다
                AddEvent("[핵 시연] 연습 판에서는 상대 키가 없습니다. 2인 방에서 해 보세요");
                return;
            }
            if (!_net.UdpReady || _partnerKeys.Length < 2) return;
            for (int i = 0; i < 10; i++)
                SendTurn(_partnerKeys[i % 2].ToString());
            AddEvent($"[핵 시연] 상대 키({_partnerKeys[0]}·{_partnerKeys[1]})로 방향 입력 10개 → 서버가 거부");
        }

        // ═══════════════════════════════════════
        // UDP STATE|tick|x,y,dir,moving,nextStepTick,stepTicks,steererId|id,ack|id,ack
        // ═══════════════════════════════════════
        static partial void HandleUdpGame(string msg)
        {
            if (_scene != Scene.InGame || !msg.StartsWith(UdpTag.STATE)) return;

            string[] parts = msg.Split('|');
            if (parts.Length < 3 || !long.TryParse(parts[1], out long tick)) return;

            // UDP 는 순서가 바뀔 수 있습니다. 이미 받은 틱보다 오래된 STATE 는 버립니다.
            if (tick <= _lastStateTick) { _stateDroppedOld++; return; }

            string[] c = parts[2].Split(',');
            if (c.Length < 7 ||
                !int.TryParse(c[0], out int x) || !int.TryParse(c[1], out int y) ||
                !long.TryParse(c[4], out long next) || !int.TryParse(c[5], out int stepTicks) ||
                !int.TryParse(c[6], out int steerer)) return;
            string dir = c[2];
            bool moving = c[3] == "1";

            int ack = _myAck;
            for (int i = 3; i < parts.Length; i++)
            {
                string[] f = parts[i].Split(',');
                if (f.Length >= 2 && int.TryParse(f[0], out int id) && id == _myId && int.TryParse(f[1], out int a)) ack = a;
            }

            _lastStateTick = tick;
            _stateReceived++;
            _myAck = ack;
            _steererId = steerer;

            long now = NowMs;
            _clock.OnTick(tick, now);
            _view.Add(tick, x, y);
            if (_predictor.OnServerState(tick, x, y, dir, moving, next, stepTicks, ack))
                _lastCorrectionMs = now;
        }

        // ═══════════════════════════════════════
        // 화면
        // ═══════════════════════════════════════
        static partial void RenderGameScene(Frame f)
        {
            switch (_scene)
            {
                case Scene.InGame:      RenderInGame(f);      break;
                case Scene.Result:      RenderResult(f);      break;
                case Scene.PartnerLeft: RenderPartnerLeft(f); break;
            }
        }

        private static void RenderResult(Frame f)
        {
            StageClear? c = _clear;
            if (c == null) return;

            f.Line($"  [ {(_practice ? "연습 클리어!" : "스테이지 클리어!")} - {c.StageName} ]", ConsoleColor.Green);
            f.Line();
            f.Line($"  팀 점수     {c.TeamScore} 점", ConsoleColor.Yellow);
            f.Line($"  클리어 시간 {FormatTime(c.ClearTimeMs)}");
            f.Line($"  시도 횟수   {c.Attempts} 번");
            f.Line();
            f.Line("  닉네임          방향 전환   코인   점수   부딪힘", ConsoleColor.DarkGray);
            foreach (PlayerResult p in c.Players)
                f.Line($"  {Screen.Pad(p.Nickname, 14)}  {p.Turns,8}   {p.Coins,4}   {p.Score,4}   {p.Deaths,6}",
                       p.PlayerId == _myId ? ConsoleColor.Green : ConsoleColor.Cyan);
            if (!_practice) f.Line("  (코인·부딪힘은 그 순간 방향을 정하고 있던 사람 몫)", ConsoleColor.DarkGray);
            f.Line();
            if (_practice) f.Line("  혼자 연습이라 랭킹·DB 에 저장하지 않았습니다. 순위는 2인 방에서 클리어해야 들어갑니다.", ConsoleColor.Gray);
            else           RenderResultRank(f, c);
            f.Line();
            f.Line("  엔터  로비로", ConsoleColor.DarkGray);
        }

        /// <summary>
        /// [배운 내용 5] 결과 화면의 순위.
        /// 서버는 판을 MySQL 에 트랜잭션으로 저장한 뒤 Redis Sorted Set 에 넣고 ZREVRANK 로 순위를 구해 CLEAR_RANK 로 보냅니다.
        /// 저장은 백그라운드 저장 큐가 하므로 STAGE_CLEAR 보다 조금 늦게 도착합니다.
        /// </summary>
        private static void RenderResultRank(Frame f, StageClear c)
        {
            ClearRank? r = _clearRank;
            if (r == null)
            {
                f.Line("  순위 계산 중... (서버 저장 큐가 MySQL 저장 → Redis 랭킹 갱신 중)", ConsoleColor.DarkGray);
                return;
            }

            if (r.Rank > 0)
            {
                var line = f.NewLine();
                line.Add(("  이번 판 순위  ", ConsoleColor.Gray));
                line.Add(($"{r.Rank} 위", ConsoleColor.Yellow));
                line.Add(($" / {r.TotalRanked} 팀", ConsoleColor.Gray));
                if (r.Rank == 1) line.Add(("   ★ 스테이지 1위!", ConsoleColor.Yellow));
            }
            else f.Line("  순위 : 없음", ConsoleColor.Gray);

            // 저장 실패 이유나 MySQL 로 대신 계산했다는 안내 (서버가 보낸 문구)
            if (r.Message != "")  f.Line("  " + r.Message, r.Saved ? ConsoleColor.DarkGray : ConsoleColor.Red);
            else if (!r.Saved)    f.Line("  이번 기록은 저장되지 않았습니다", ConsoleColor.Red);

            if (r.Top.Count > 0)
            {
                // 창이 작아도(윈도우 터미널 기본 30줄) 한 화면에 들어가게 결과 화면에는 TOP 5 만 보여 줍니다.
                // 우리 팀이 6~10위면 그 줄도 같이 보여 줍니다. 전체 TOP 10 은 로비의 랭킹 화면에서 볼 수 있습니다.
                List<RankEntry> shown = r.Top.Where(e => e.Rank <= 5 || e.MatchId == r.MatchId).ToList();
                f.Line();
                f.Line($"  [ {c.StageName} TOP 5 ]  (전체 순위는 로비 3번)", ConsoleColor.White);
                RenderRankTable(f, shown, highlightMatchId: r.MatchId);
            }
        }

        private static void RenderPartnerLeft(Frame f)
        {
            f.Line("  [ 상대 이탈 ]", ConsoleColor.Yellow);
            f.Line();
            f.Line($"  {_leftNick} 님이 게임에서 나갔습니다.");
            f.Line("  이번 판은 중간 이탈로 끝났고 랭킹에는 들어가지 않습니다.");
            f.Line();
            f.Line("  엔터  로비로", ConsoleColor.DarkGray);
        }

        // ── 이번 프레임에 그릴 캐릭터 위치 (한 프레임 안에서는 같은 값을 씁니다) ──
        private static (double X, double Y) _drawPos;
        private static (double X, double Y)? _ghostPos;
        private static string _drawDir = MazeRules.NO_DIR;
        private static bool   _drawMoving;

        private static void ComputeDrawPositions()
        {
            long now = NowMs;
            double nowTick = _clock.Now(now);

            // 서버가 확인한 위치: 보간이 켜져 있으면 100ms 전 서버 시각을 부드럽게, 꺼져 있으면 받은 칸 그대로
            (double X, double Y) server = _interpOn
                ? _view.Sample(nowTick - Interpolator.RENDER_DELAY_MS / _clock.TickMs)
                : (_predictor.ServerX, _predictor.ServerY);

            if (_predOn)
            {
                var p = _predictor.Predict(nowTick);
                _drawPos = (p.X, p.Y);
                _drawDir = p.Dir;
                _drawMoving = p.Moving;
                // 예측과 서버 확인 위치가 한 칸 이상 벌어지면(지연·보정·핵 거부) 같이 보여 줍니다
                _ghostPos = Math.Abs(server.X - p.X) + Math.Abs(server.Y - p.Y) >= 1.0 ? server : null;
            }
            else
            {
                _drawPos = server;
                _drawDir = _predictor.ServerDir;
                _drawMoving = _predictor.ServerMoving;
                _ghostPos = null;
            }
        }

        private static void RenderInGame(Frame f)
        {
            ComputeDrawPositions();
            long now = NowMs;

            string steer = _steererId == 0 ? "" : $"  ({NameOf(_steererId)})";
            string heading = !_drawMoving
                ? (now < _frozenUntilMs ? "대기" : "출발 전 - 아무 방향키로 출발!")
                : $"{MazeRules.DirName(_drawDir)}{steer}";

            var hud = new List<(string, ConsoleColor)>
            {
                ($"스테이지  {_stageName}  (한 칸 {_stepMs / 1000.0:F2}초)", ConsoleColor.White),
                (_practice ? "판 번호   연습 (저장 안 함)" : $"판 번호   #{_matchId}", ConsoleColor.DarkGray),
                ($"시도      {_attempt} 번째",                          ConsoleColor.Gray),
                ($"경과      {FormatTime(now)}",                        ConsoleColor.Gray),
                ($"팀 점수   {_teamScore}",                             ConsoleColor.Yellow),
                ($"나   {MazeRules.KeysShort(_myKeys)}  {_myNick}  {_myScore}점",          ConsoleColor.Green),
                (_practice ? "상대 없음 (혼자 연습)" : $"상대 {MazeRules.KeysShort(_partnerKeys)}  {_partnerNick}  {_partnerScore}점", ConsoleColor.Cyan),
                ($"진행      {heading}",                                _drawMoving ? ConsoleColor.White : ConsoleColor.Yellow),
                (FrozenText(now),                                      ConsoleColor.Red),
                ("## 벽  XX 장애물 (부딪히면 둘 다 처음부터)",         ConsoleColor.DarkGray),
                ("$ 코인  <> 보석  [] 종점  @@ 캐릭터",                ConsoleColor.DarkGray),
            };

            for (int y = 0; y < _grid.Height; y++)
            {
                var line = f.NewLine();
                line.Add(("  ", ConsoleColor.Gray));
                AppendMapRow(line, y, now);
                line.Add(("   ", ConsoleColor.Gray));
                if (y < hud.Count) line.Add(hud[y]);
            }

            f.Line();
            foreach (string e in _events) f.Line("  " + e, ConsoleColor.Gray);
            for (int i = _events.Count; i < 4; i++) f.Line();
            f.Line();

            bool justCorrected = now - _lastCorrectionMs < 700;
            f.Line(_predOn
                   ? $"  [예측] 보낸 seq {_seq} · 서버 처리 seq {_myAck} · 확인 대기 입력 {_predictor.PendingCount}개 · " +
                     $"보정 {_predictor.Corrections}회{(justCorrected ? "  ← 서버 위치로 맞춤" : "")}"
                   : "  [예측 꺼짐] 서버가 확인한 위치만 그림 (내 입력도 왕복 지연 뒤에 보임)",
                   justCorrected && _predOn ? ConsoleColor.Yellow : ConsoleColor.DarkGray);
            f.Line(_interpOn
                   ? $"  [보간] 서버 위치 = {Interpolator.RENDER_DELAY_MS}ms 전 상태를 부드럽게 · 그리는 틱 {_view.RenderTick:F1} / 받은 틱 {_clock.LatestTick}"
                   : "  [보간 꺼짐] 서버 위치를 받은 칸 그대로 그림",
                   ConsoleColor.DarkGray);
            f.Line($"  [UDP] STATE {_stateReceived}개 받음 · 순서가 늦어 버린 것 {_stateDroppedOld}개 · 서버 위치 ({_predictor.ServerX},{_predictor.ServerY})",
                   ConsoleColor.DarkGray);
            f.Line($"  내 키 {string.Join(" ", _myKeys.ToCharArray())}   H 핵 시연   L 지연({_net.LagMs}ms)   " +
                   $"P 예측 {(_predOn ? "끄기" : "켜기")}   I 보간 {(_interpOn ? "끄기" : "켜기")}   Q 나가기",
                   ConsoleColor.DarkGray);
        }

        private static string FrozenText(long now)
        {
            long left = _frozenUntilMs - now;
            return left > 0 ? $"{_crashText} {left / 1000.0:F1}초 뒤 다시" : "";
        }

        /// <summary>맵 한 줄을 한 칸 = 글자 2개로 그립니다. 캐릭터는 반 칸(글자 1개) 단위로 그립니다.</summary>
        private static void AppendMapRow(List<(string Text, ConsoleColor Color)> line, int y, long now)
        {
            int w = _grid.Width * 2;
            var chars  = new char[w];
            var colors = new ConsoleColor[w];

            for (int x = 0; x < _grid.Width; x++)
            {
                (string glyph, ConsoleColor color) = _grid[x, y] switch
                {
                    Tile.Wall     => ("##", ConsoleColor.DarkGray),
                    Tile.Obstacle => ("XX", ConsoleColor.Red),
                    Tile.Coin     => ("$ ", ConsoleColor.Yellow),
                    Tile.Gem      => ("<>", ConsoleColor.Magenta),
                    Tile.Goal     => ("[]", ConsoleColor.Green),
                    _             => (". ", ConsoleColor.DarkGray),
                };
                chars[x * 2] = glyph[0]; chars[x * 2 + 1] = glyph[1];
                colors[x * 2] = colors[x * 2 + 1] = color;
            }

            // 출발점 표시
            if (_startY == y && _grid[_startX, y] == Tile.Empty) Put(chars, colors, _startX * 2, "S ", ConsoleColor.DarkCyan);

            // 재시작 대기 중에는 부딪힌 자리에 ** 표시
            if (_crashMark is { } m && m.Y == y && _frozenUntilMs > now)
                Put(chars, colors, m.X * 2, "**", ConsoleColor.Red);

            // 서버가 확인한 위치 (예측과 벌어졌을 때만)
            if (_ghostPos is { } g && Row(g.Y) == y)
                Put(chars, colors, Col(g.X), "()", ConsoleColor.DarkYellow);

            // 캐릭터
            if (Row(_drawPos.Y) == y)
                Put(chars, colors, Col(_drawPos.X), "@@", now < _frozenUntilMs ? ConsoleColor.DarkGray : ConsoleColor.Green);

            int start = 0;
            for (int i = 1; i <= w; i++)
            {
                if (i == w || colors[i] != colors[start])
                {
                    line.Add((new string(chars, start, i - start), colors[start]));
                    start = i;
                }
            }
        }

        private static int Col(double x) => (int)Math.Round(x * 2, MidpointRounding.AwayFromZero);
        private static int Row(double y) => (int)Math.Round(y, MidpointRounding.AwayFromZero);

        private static void Put(char[] chars, ConsoleColor[] colors, int col, string glyph, ConsoleColor color)
        {
            for (int i = 0; i < glyph.Length; i++)
            {
                int c = col + i;
                if (c < 0 || c >= chars.Length) continue;
                chars[c] = glyph[i];
                colors[c] = color;
            }
        }
    }
}
