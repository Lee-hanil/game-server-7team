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

        // ── 나 ──
        private static int _meX, _meY;

        // ── 상대 ──
        private static int    _partnerId;
        private static string _partnerNick = "";
        private static int    _partnerX, _partnerY;

        /// <summary>최근 사건 몇 줄 (코인, 사망 등)</summary>
        private static readonly List<string> _events = new();

        static partial void HandleGameTcp(int type, JObject p)
        {
            switch (type)
            {
                case PacketType.GAME_START:
                    OnGameStart(p.ToObject<GameStart>()!);
                    break;
            }
        }

        private static void OnGameStart(GameStart g)
        {
            _matchId    = g.MatchId;
            _stageName  = g.StageName;
            _grid       = new MazeGrid(g.Rows);
            _attempt    = g.Attempt;
            _itemScores = g.ItemScores;
            _events.Clear();

            foreach (PlayerPos p in g.Players)
            {
                if (p.PlayerId == _myId) { _meX = p.X; _meY = p.Y; }
                else { _partnerId = p.PlayerId; _partnerNick = p.Nickname; _partnerX = p.X; _partnerY = p.Y; }
            }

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
            if (_scene != Scene.InGame) return;

            if (key.Key is ConsoleKey.Escape or ConsoleKey.Q)
            {
                _net.Send(new RoomLeave());
                ChangeScene(Scene.Lobby);
                ShowNotice("게임에서 나왔습니다");
            }
        }

        // ═══════════════════════════════════════
        // 화면
        // ═══════════════════════════════════════
        static partial void RenderGameScene(Frame f)
        {
            if (_scene == Scene.InGame) RenderInGame(f);
        }

        private static void RenderInGame(Frame f)
        {
            var hud = new List<(string, ConsoleColor)>
            {
                ($"스테이지  {_stageName}",                  ConsoleColor.White),
                ($"판 번호   #{_matchId}",                    ConsoleColor.DarkGray),
                ($"시도      {_attempt} 번째",                ConsoleColor.Gray),
                ($"경과      {FormatTime((long)_elapsed.Elapsed.TotalMilliseconds)}", ConsoleColor.Gray),
                ("", ConsoleColor.Gray),
                ($"@@ 나   {_myNick}",                        ConsoleColor.Green),
                ($"&& 상대 {_partnerNick}",                   ConsoleColor.Cyan),
                ("", ConsoleColor.Gray),
                ("## 벽   XX 장애물(닿으면 둘 다 재시작)",     ConsoleColor.DarkGray),
                ("$  코인 <> 보석    [] 종점",                ConsoleColor.DarkGray),
            };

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
            f.Line("  W A S D 이동    Q 나가기", ConsoleColor.DarkGray);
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

            // 상대 → 나 순서로 덮어써서 같은 칸이면 내가 보입니다
            if (_partnerY == y) Put(chars, colors, _partnerX * 2, "&&", ConsoleColor.Cyan);
            if (_meY == y)      Put(chars, colors, _meX * 2,      "@@", ConsoleColor.Green);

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
