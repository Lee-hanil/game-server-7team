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
    ///  두 사람이 캐릭터 "하나"를 같이 움직입니다.
    ///   - 방장은 W·S(세로), 들어온 사람은 A·D(가로) 키만 가집니다.
    ///   - 처음 방향을 누르면 출발하고, 그 뒤로는 멈출 수 없습니다.
    ///     스테이지마다 정해진 간격(StepMs)으로 한 칸씩 나아가고, 키는 방향만 바꿉니다.
    ///   - 벽이나 장애물에 부딪히면 둘 다 출발점에서 다시 시작합니다.
    ///   - 종점에 닿으면 클리어.
    ///
    ///  이동 속도는 서버가 정한 간격으로만 나아가므로 클라이언트가 빨리 갈 방법이 없고,
    ///  방향 입력 자체도 토큰 버킷으로 개수를 제한합니다 (입력 연타·조작 클라이언트 차단).
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MazeRules
    {
        /// <summary>서버 틱 간격 (초당 30번)</summary>
        public const int TICK_MS = 33;

        /// <summary>스테이지에 값이 없을 때 쓰는 한 칸 이동 간격</summary>
        public const int DEFAULT_STEP_MS = 200;
        /// <summary>이것보다 빠른 스테이지는 만들 수 없습니다 (틱 3개)</summary>
        public const int MIN_STEP_MS = 100;

        /// <summary>방향 입력 토큰이 하나 차는 간격. 초당 10번까지 방향을 바꿀 수 있습니다.</summary>
        public const int INPUT_INTERVAL_MS = 100;
        /// <summary>입력이 몰려 와도 봐주는 개수 (토큰 버킷 크기)</summary>
        public const int INPUT_BURST = 3;

        /// <summary>사망 후 재시작까지 입력을 받지 않는 시간</summary>
        public const int RESPAWN_FREEZE_MS = 1000;

        /// <summary>아직 출발 전이라 방향이 없음</summary>
        public const string NO_DIR = "-";

        /// <summary>자리 순서(0 = 방장, 1 = 들어온 사람)마다 맡는 키</summary>
        public static string KeysFor(int slot) => slot == 0 ? "WS" : "AD";

        /// <summary>혼자 연습할 때는 네 방향 키를 모두 맡습니다</summary>
        public const string PRACTICE_KEYS = "WASD";

        public static string KeysName(string keys) => keys switch
        {
            "WS" => "W·S (위·아래)",
            "AD" => "A·D (왼쪽·오른쪽)",
            _    => KeysShort(keys) + " (전부)",
        };

        /// <summary>"WS" → "W·S"</summary>
        public static string KeysShort(string keys) => string.Join("·", keys.ToCharArray());

        /// <summary>한 칸 이동 간격을 틱 수로 (서버와 클라가 같은 값을 쓰도록)</summary>
        public static int StepTicks(int stepMs) =>
            Math.Max(MIN_STEP_MS / TICK_MS, (int)Math.Round(Math.Max(stepMs, MIN_STEP_MS) / (double)TICK_MS));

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

        public static string DirName(string dir) => dir switch
        {
            "W" => "위", "S" => "아래", "A" => "왼쪽", "D" => "오른쪽", _ => "정지",
        };

        /// <summary>
        /// 한 칸 나아가기를 시도합니다. 벽이나 맵 밖이면 false — 이 게임에서는 "부딪혀서 사망" 입니다.
        /// 들어간 칸의 효과는 호출한 쪽이 이 순서로 판정합니다: 장애물(사망) → 코인(획득) → 종점(클리어)
        /// </summary>
        public static bool TryStep(MazeGrid grid, int x, int y, string dir, out int nx, out int ny)
        {
            nx = x; ny = y;
            if (!TryParseDir(dir, out int dx, out int dy)) return false;

            int tx = x + dx, ty = y + dy;
            nx = tx; ny = ty;   // 실패해도 부딪힌 칸을 알려 줍니다
            if (!grid.InBounds(tx, ty)) return false;
            return grid[tx, ty] != Tile.Wall;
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
