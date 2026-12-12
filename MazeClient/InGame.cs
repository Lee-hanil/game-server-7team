using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    /// <summary>인게임 화면 (GAME_START 부터 클리어 / 상대 이탈까지)</summary>
    public static partial class Program
    {
        private static long     _matchId;
        private static string   _stageName = "";
        private static MazeGrid _grid = null!;
        private static int      _attempt;
        private static readonly Stopwatch _elapsed = new();
        private static Dictionary<string, int> _itemScores = new();

        // ── 나 (클라 예측) ──
        private static readonly Predictor _me = new();

        // ── 상대 ──
        private static int    _partnerId;
        private static string _partnerNick = "";
        /// <summary>서버가 마지막으로 알려 준 상대 칸 (보간 전 원본)</summary>
        private static int    _partnerX, _partnerY;
        /// <summary>상대는 100ms 전 서버 상태를 부드럽게 이어 그립니다 (Interpolation.cs)</summary>
        private static readonly Interpolator _partnerView = new();
        /// <summary>I 키로 보간을 끄면 받은 칸을 그대로 그립니다 (비교 시연용)</summary>
        private static bool _interpOn = true;
        private static double _tickMs = MazeRules.TICK_MS;

        /// <summary>최근 사건 몇 줄 (코인, 사망 등)</summary>
        private static readonly List<string> _events = new();

        // ── 이동 입력 ──
        private static int  _seq;
        private static long _lastMoveSentMs = -100000;
        /// <summary>이번 프레임에 눌린 이동 방향 (여러 개 눌렸으면 마지막 것)</summary>
        private static string? _wantDir;

        // ── 서버 위치 동기화 ──
        private static long _lastStateTick = -1;
        private static int  _stateReceived, _stateDroppedOld;
        private static int  _serverAck;
        private static long _lastCorrectionMs = -100000;

        // ── 점수·상태 (서버가 알려 준 값만 씀) ──
        private static int  _myScore, _partnerScore, _teamScore;
        private static bool _meArrived, _partnerArrived;
        /// <summary>재시작 대기가 끝나는 시각 (경과 시간 기준 ms)</summary>
        private static long _frozenUntilMs;
        /// <summary>죽은 자리 표시 (잠깐 보여 줌)</summary>
        private static List<PlayerPos> _deathMarks = new();
        private static string _deathText = "";

        // ── 결과 ──
        private static StageClear? _clear;
        /// <summary>판 저장이 끝난 뒤 서버가 따로 보내 주는 순위 (저장 큐가 처리하므로 조금 늦게 옵니다)</summary>
        private static ClearRank?  _clearRank;
        private static string _leftNick = "";

        static partial void HandleGameTcp(int type, JObject p)
        {
            switch (type)
            {
                case PacketType.GAME_START:     OnGameStart(p.ToObject<GameStart>()!);         break;
                case PacketType.COIN_PICKED:    OnCoinPicked(p.ToObject<CoinPicked>()!);       break;
                case PacketType.PLAYER_DIED:    OnPlayerDied(p.ToObject<PlayerDied>()!);       break;
                case PacketType.PLAYER_ARRIVED: OnPlayerArrived(p.ToObject<PlayerArrived>()!); break;
                case PacketType.STAGE_CLEAR:    OnStageClear(p.ToObject<StageClear>()!);       break;
                case PacketType.PARTNER_LEFT:   OnPartnerLeft(p.ToObject<PartnerLeft>()!);     break;
                case PacketType.CLEAR_RANK:
                    ClearRank r = p.ToObject<ClearRank>()!;
                    if (r.MatchId == _matchId) _clearRank = r;
                    break;
            }
        }

        private static string NameOf(int playerId) => playerId == _myId ? "나" : _partnerNick;

        private static void OnCoinPicked(CoinPicked c)
        {
            if (_scene != Scene.InGame) return;
            _grid[c.X, c.Y] = Tile.Empty;
            if (c.PlayerId == _myId) _myScore = c.PlayerScore; else _partnerScore = c.PlayerScore;
            _teamScore = c.TeamScore;
            AddEvent($"{NameOf(c.PlayerId)} {(c.Tile == Tile.Gem ? "보석" : "코인")} +{c.ItemScore}  (팀 {c.TeamScore}점)");
        }

        private static void OnPlayerDied(PlayerDied d)
        {
            if (_scene != Scene.InGame) return;

            // 코인 다시 배치: 아이템 칸을 모두 지우고 서버가 보낸 목록대로 다시 놓습니다
            for (int y = 0; y < _grid.Height; y++)
                for (int x = 0; x < _grid.Width; x++)
                    if (Tile.IsItem(_grid[x, y])) _grid[x, y] = Tile.Empty;
            foreach (CoinPos c in d.Coins) _grid[c.X, c.Y] = c.Tile;

            foreach (PlayerPos p in d.Positions)
            {
                if (p.PlayerId == _myId) _me.Reset(_grid, p.X, p.Y);   // 확인 안 된 입력도 버립니다
                else { _partnerX = p.X; _partnerY = p.Y; _partnerView.Reset(p.X, p.Y, _tickMs, resetClock: false); }
            }

            _attempt = d.Attempt;
            _myScore = _partnerScore = _teamScore = 0;
            _meArrived = _partnerArrived = false;
            _frozenUntilMs = (long)_elapsed.Elapsed.TotalMilliseconds + d.FreezeMs;
            _deathMarks = d.DeathPositions;
            _deathText = string.Join(", ", d.DeadPlayerIds.Select(NameOf)) + " 사망!";
            AddEvent($"{_deathText}  둘 다 새 출발점에서 다시 시작 (시도 {d.Attempt})");
        }

        private static void OnPlayerArrived(PlayerArrived a)
        {
            if (_scene != Scene.InGame) return;
            if (a.PlayerId == _myId) _meArrived = true; else _partnerArrived = true;
            AddEvent(a.PlayerId == _myId ? "종점 도착! 상대를 기다립니다" : $"{_partnerNick} 종점 도착, 기다리는 중");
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

        private static void OnGameStart(GameStart g)
        {
            _matchId    = g.MatchId;
            _stageName  = g.StageName;
            _grid       = new MazeGrid(g.Rows);
            _attempt    = g.Attempt;
            _itemScores = g.ItemScores;
            _tickMs     = g.TickMs > 0 ? g.TickMs : MazeRules.TICK_MS;
            _events.Clear();
            _stateReceived = _stateDroppedOld = 0;

            foreach (PlayerPos p in g.Players)
            {
                if (p.PlayerId == _myId) _me.Reset(_grid, p.X, p.Y);
                else
                {
                    _partnerId = p.PlayerId; _partnerNick = p.Nickname; _partnerX = p.X; _partnerY = p.Y;
                    _partnerView.Reset(p.X, p.Y, _tickMs, resetClock: true);
                }
            }

            _lastStateTick = -1;
            _wantDir = null;
            _myScore = _partnerScore = _teamScore = 0;
            _meArrived = _partnerArrived = false;
            _frozenUntilMs = 0;
            _deathMarks = new();
            _clear = null;
            _clearRank = null;
            _elapsed.Restart();
            AddEvent($"게임 시작! 상대 : {_partnerNick}");
            ChangeScene(Scene.InGame);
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

            switch (key.Key)
            {
                case ConsoleKey.W: case ConsoleKey.UpArrow:    _wantDir = "W"; break;
                case ConsoleKey.S: case ConsoleKey.DownArrow:  _wantDir = "S"; break;
                case ConsoleKey.A: case ConsoleKey.LeftArrow:  _wantDir = "A"; break;
                case ConsoleKey.D: case ConsoleKey.RightArrow: _wantDir = "D"; break;

                case ConsoleKey.H:
                    SpeedHackTest();
                    break;

                case ConsoleKey.I:
                    _interpOn = !_interpOn;
                    AddEvent(_interpOn ? "[시연] 상대 보간 켬 (100ms 전 상태를 부드럽게)" : "[시연] 상대 보간 끔 (받은 칸 그대로)");
                    break;

                case ConsoleKey.L:
                    _net.LagMs = _net.LagMs switch { 0 => 100, 100 => 200, _ => 0 };
                    AddEvent($"[시연] 인공 지연 {_net.LagMs}ms (UDP 왕복)");
                    break;

                case ConsoleKey.Escape:
                case ConsoleKey.Q:
                    _net.Send(new RoomLeave());
                    ChangeScene(Scene.Lobby);
                    ShowNotice("게임에서 나왔습니다");
                    break;
            }
        }

        /// <summary>
        /// 키를 다 읽은 뒤 한 번 부릅니다.
        /// 키를 꾹 누르면 OS 키 반복으로 초당 30번씩 들어오는데,
        /// 정상 클라이언트는 120ms 에 한 칸만 보냅니다 (서버 제한 100ms 보다 조금 느리게).
        /// </summary>
        static partial void GameKeysDone()
        {
            if (_scene != Scene.InGame || _wantDir == null) return;

            long now = (long)_elapsed.Elapsed.TotalMilliseconds;

            // 재시작 대기 중이거나 종점에서 기다리는 중이면 보내지 않습니다 (보내도 서버가 무시)
            if (now < _frozenUntilMs || _meArrived) { _wantDir = null; return; }

            if (now - _lastMoveSentMs >= MazeRules.CLIENT_MOVE_INTERVAL_MS)
            {
                SendMove(_wantDir);
                _lastMoveSentMs = now;
            }
            _wantDir = null;
        }

        private static void SendMove(string dir)
        {
            if (!_net.UdpReady) return;
            _seq++;
            _lastSentDir = dir;
            _net.SendUdp($"{UdpTag.MOVE}|{_myId}|{_seq}|{dir}");

            // 서버 답을 기다리지 않고 바로 움직여 봅니다 (클라 예측)
            _me.ApplyLocal(_seq, dir);
        }

        /// <summary>
        /// [치팅 방어 시연] 조작된 클라이언트처럼 이동 입력 10개를 한 번에 보냅니다.
        /// 서버는 초당 10칸(버스트 2칸)까지만 움직여 주고 나머지는 거부합니다.
        /// </summary>
        private static void SpeedHackTest()
        {
            string dir = _lastSentDir ?? "D";
            for (int i = 0; i < 10; i++) SendMove(dir);
            AddEvent($"[핵 시연] '{dir}' 이동 10개를 한 번에 보냄 → 서버가 속도 제한");
        }

        private static string? _lastSentDir;

        // ═══════════════════════════════════════
        // UDP STATE|tick|id,x,y,ack|id,x,y,ack
        // ═══════════════════════════════════════
        static partial void HandleUdpGame(string msg)
        {
            if (_scene != Scene.InGame || !msg.StartsWith(UdpTag.STATE)) return;

            string[] parts = msg.Split('|');
            if (parts.Length < 2 || !long.TryParse(parts[1], out long tick)) return;

            // UDP 는 순서가 바뀔 수 있습니다. 이미 받은 틱보다 오래된 STATE 는 버립니다.
            if (tick <= _lastStateTick) { _stateDroppedOld++; return; }
            _lastStateTick = tick;
            _stateReceived++;
            long nowMs = (long)_elapsed.Elapsed.TotalMilliseconds;

            for (int i = 2; i < parts.Length; i++)
            {
                string[] f = parts[i].Split(',');
                if (f.Length < 4) continue;
                if (!int.TryParse(f[0], out int id) || !int.TryParse(f[1], out int x) ||
                    !int.TryParse(f[2], out int y)  || !int.TryParse(f[3], out int ack)) continue;

                if (id == _myId)
                {
                    _serverAck = ack;
                    if (_me.Reconcile(x, y, ack)) _lastCorrectionMs = (long)_elapsed.Elapsed.TotalMilliseconds;
                }
                else if (id == _partnerId)
                {
                    _partnerX = x; _partnerY = y;
                    _partnerView.Add(tick, x, y, nowMs);
                }
            }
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

            f.Line($"  [ 스테이지 클리어! - {c.StageName} ]", ConsoleColor.Green);
            f.Line();
            f.Line($"  팀 점수     {c.TeamScore} 점", ConsoleColor.Yellow);
            f.Line($"  클리어 시간 {FormatTime(c.ClearTimeMs)}");
            f.Line($"  시도 횟수   {c.Attempts} 번");
            f.Line();
            f.Line("  닉네임          코인   점수   사망", ConsoleColor.DarkGray);
            foreach (PlayerResult p in c.Players)
                f.Line($"  {Screen.Pad(p.Nickname, 14)}  {p.Coins,4}   {p.Score,4}   {p.Deaths,4}",
                       p.PlayerId == _myId ? ConsoleColor.Green : ConsoleColor.Cyan);
            f.Line();
            RenderResultRank(f, c);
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
                f.Line();
                f.Line($"  [ {c.StageName} TOP {r.Top.Count} ]", ConsoleColor.White);
                RenderRankTable(f, r.Top, highlightMatchId: r.MatchId);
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

        private static void RenderInGame(Frame f)
        {
            var hud = new List<(string, ConsoleColor)>
            {
                ($"스테이지  {_stageName}",                  ConsoleColor.White),
                ($"판 번호   #{_matchId}",                    ConsoleColor.DarkGray),
                ($"시도      {_attempt} 번째",                ConsoleColor.Gray),
                ($"경과      {FormatTime((long)_elapsed.Elapsed.TotalMilliseconds)}", ConsoleColor.Gray),
                ($"팀 점수   {_teamScore}",                   ConsoleColor.Yellow),
                ($"@@ 나   {_myNick}  {_myScore}점{(_meArrived ? "  [도착, 대기 중]" : "")}",           ConsoleColor.Green),
                ($"&& 상대 {_partnerNick}  {_partnerScore}점{(_partnerArrived ? "  [도착, 대기 중]" : "")}", ConsoleColor.Cyan),
                (FrozenText(), ConsoleColor.Red),
                ("## 벽   XX 장애물(닿으면 둘 다 재시작)",     ConsoleColor.DarkGray),
                ("$  코인 <> 보석    [] 종점",                ConsoleColor.DarkGray),
            };

            _partnerDraw = PartnerDrawPos();   // 한 프레임 안에서는 같은 위치를 씁니다
            for (int y = 0; y < _grid.Height; y++)
            {
                var line = f.NewLine();
                line.Add(("  ", ConsoleColor.Gray));
                AppendMapRow(line, y);
                line.Add(("   ", ConsoleColor.Gray));
                if (y < hud.Count) line.Add(hud[y]);
            }

            f.Line();
            foreach (string e in _events) f.Line("  " + e, ConsoleColor.Gray);
            for (int i = _events.Count; i < 4; i++) f.Line();
            f.Line();
            bool justCorrected = (long)_elapsed.Elapsed.TotalMilliseconds - _lastCorrectionMs < 700;
            f.Line($"  [예측] 보낸 seq {_seq} · 서버 처리 seq {_serverAck} · 확인 대기 입력 {_me.PendingCount}개 · " +
                   $"보정 {_me.Corrections}회{(justCorrected ? "  ← 서버 위치로 되돌림" : "")}",
                   justCorrected ? ConsoleColor.Yellow : ConsoleColor.DarkGray);
            f.Line(_interpOn
                   ? $"  [보간] 상대 = {Interpolator.RENDER_DELAY_MS}ms 전 서버 상태 · 그리는 틱 {_partnerView.RenderTick:F1} / 받은 틱 {_partnerView.LatestTick}"
                   : "  [보간 꺼짐] 상대를 받은 칸 그대로 그림",
                   ConsoleColor.DarkGray);
            f.Line($"  [UDP] STATE {_stateReceived}개 받음 · 순서가 늦어 버린 것 {_stateDroppedOld}개", ConsoleColor.DarkGray);
            f.Line($"  W A S D 이동   H 스피드핵 시연   L 인공 지연({_net.LagMs}ms)   I 보간 {(_interpOn ? "끄기" : "켜기")}   Q 나가기", ConsoleColor.DarkGray);
        }

        private static string FrozenText()
        {
            long left = _frozenUntilMs - (long)_elapsed.Elapsed.TotalMilliseconds;
            return left > 0 ? $"{_deathText} {left / 1000.0:F1}초 뒤 재시작" : "";
        }

        /// <summary>맵 한 줄을 한 칸 = 글자 2개로 그립니다. 같은 색은 한 조각으로 묶습니다.</summary>
        private static void AppendMapRow(List<(string Text, ConsoleColor Color)> line, int y)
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

            // 재시작 대기 중에는 죽은 자리에 ** 표시
            if (_frozenUntilMs > (long)_elapsed.Elapsed.TotalMilliseconds)
                foreach (PlayerPos d in _deathMarks)
                    if (d.Y == y) Put(chars, colors, d.X * 2, "**", ConsoleColor.Red);

            // 상대 → 나 순서로 덮어써서 같은 칸이면 내가 보입니다
            // 상대는 보간된 소수 좌표를 반 칸(글자 1개) 단위로 그립니다
            (int pCol, int pRow) = _partnerDraw;
            if (pRow == y) Put(chars, colors, pCol, "&&", ConsoleColor.Cyan);
            // 예측 위치와 서버 위치가 다르면(보정 직전) 서버 위치를 흐리게 보여 줍니다
            if ((_me.ServerX != _me.X || _me.ServerY != _me.Y) && _me.ServerY == y)
                Put(chars, colors, _me.ServerX * 2, "()", ConsoleColor.DarkGreen);
            if (_me.Y == y) Put(chars, colors, _me.X * 2, "@@", ConsoleColor.Green);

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

        private static (int Col, int Row) _partnerDraw;

        private static (int Col, int Row) PartnerDrawPos()
        {
            if (!_interpOn) return (_partnerX * 2, _partnerY);
            (double px, double py) = _partnerView.Sample((long)_elapsed.Elapsed.TotalMilliseconds);
            return ((int)Math.Round(px * 2, MidpointRounding.AwayFromZero), (int)Math.Round(py, MidpointRounding.AwayFromZero));
        }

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
