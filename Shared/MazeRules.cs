using System;
using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>맵 칸 문자 (기획서 "게임 규칙" 표)</summary>
    public static class Tile
    {
        public const char Empty    = '.';
        public const char Wall     = '#';
        public const char Obstacle = 'X';
        public const char Coin     = 'C';
        public const char Gem      = 'D';   // 점수가 큰 코인 (item_types 로 점수 결정)
        public const char Goal     = 'G';
        public const char Spawn    = 'S';   // 게임 중에는 빈칸과 같음

        public static bool IsItem(char c) => c == Coin || c == Gem;
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  이동 규칙 — 서버 판정과 클라이언트 예측이 같은 코드를 씁니다
    ///
    ///  서버는 이 규칙으로 "진짜" 위치를 정하고,
    ///  클라이언트는 서버 답을 기다리지 않고 같은 규칙으로 미리 움직여 봅니다 (클라 예측).
    ///  규칙이 같으니 평소에는 예측이 맞고, 틀리면 서버 위치로 되돌립니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MazeRules
    {
        /// <summary>서버 틱 간격 (초당 30번)</summary>
        public const int TICK_MS = 33;

        /// <summary>서버가 허용하는 한 칸 이동 최소 간격. 초당 10칸이 최대 속도입니다.</summary>
        public const int MOVE_INTERVAL_MS = 100;

        /// <summary>네트워크 지연으로 입력이 몰려 와도 봐주는 개수 (토큰 버킷 크기)</summary>
        public const int MOVE_BURST = 2;

        /// <summary>정상 클라이언트가 스스로 지키는 간격. 서버 제한보다 조금 느리게 보내서 걸리지 않게 합니다.</summary>
        public const int CLIENT_MOVE_INTERVAL_MS = 120;

        /// <summary>사망 후 재시작까지 입력을 받지 않는 시간</summary>
        public const int RESPAWN_FREEZE_MS = 1000;

        public static bool TryParseDir(string s, out int dx, out int dy)
        {
            dx = 0; dy = 0;
            switch (s)
            {
                case "W": dy = -1; return true;   // 위 (y 는 위에서부터 0)
                case "S": dy =  1; return true;   // 아래
                case "A": dx = -1; return true;   // 왼쪽
                case "D": dx =  1; return true;   // 오른쪽
                default: return false;
            }
        }

        /// <summary>
        /// 한 칸 이동을 시도합니다. 벽이나 맵 밖이면 false (제자리).
        /// 들어간 칸의 효과(장애물·코인·종점)는 호출한 쪽이 이 순서로 판정합니다:
        ///   벽 확인 → 장애물(사망) → 코인(획득) → 종점(도착)
        /// </summary>
        public static bool TryStep(MazeGrid grid, int x, int y, string dir, out int nx, out int ny)
        {
            nx = x; ny = y;
            if (!TryParseDir(dir, out int dx, out int dy)) return false;

            int tx = x + dx, ty = y + dy;
            if (!grid.InBounds(tx, ty)) return false;
            if (grid[tx, ty] == Tile.Wall) return false;

            nx = tx; ny = ty;
            return true;
        }
    }

    /// <summary>격자 맵. [x, y] 로 칸을 읽고 씁니다 (x = 열, y = 행, 왼쪽 위가 0,0).</summary>
    public class MazeGrid
    {
        private readonly char[,] _cells;

        public int Width  { get; }
        public int Height { get; }

        public MazeGrid(IReadOnlyList<string> rows)
        {
            if (rows.Count == 0) throw new ArgumentException("빈 맵입니다");

            Height = rows.Count;
            Width  = rows[0].Length;
            _cells = new char[Width, Height];

            for (int y = 0; y < Height; y++)
            {
                if (rows[y].Length != Width)
                    throw new ArgumentException($"{y}번째 줄 길이가 {rows[y].Length} 입니다 (기대 {Width})");

                for (int x = 0; x < Width; x++)
                    _cells[x, y] = rows[y][x];
            }
        }

        public char this[int x, int y]
        {
            get => _cells[x, y];
            set => _cells[x, y] = value;
        }

        public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

        public List<string> ToRows()
        {
            var rows = new List<string>(Height);
            var buf  = new char[Width];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++) buf[x] = _cells[x, y];
                rows.Add(new string(buf));
            }
            return rows;
        }
    }
}
