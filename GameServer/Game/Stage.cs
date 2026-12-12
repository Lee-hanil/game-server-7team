using System;
using System.Collections.Generic;
using System.Linq;

namespace MazeEscape
{
    /// <summary>스테이지 맵 하나 (DB stages 한 행)</summary>
    public class Stage
    {
        public int    Id     { get; }
        public string Name   { get; }
        public IReadOnlyList<string> Rows { get; }
        public int    Width  => Rows[0].Length;
        public int    Height => Rows.Count;

        /// <summary>출발점 후보 (맵의 S 칸)</summary>
        public IReadOnlyList<(int X, int Y)> Spawns { get; }

        public int TotalCoins { get; }

        public Stage(int id, string name, IReadOnlyList<string> rows)
        {
            Id   = id;
            Name = name;
            Rows = rows;

            var grid = new MazeGrid(rows);   // 줄 길이가 다르면 여기서 예외
            var spawns = new List<(int, int)>();
            int coins = 0;

            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    char c = grid[x, y];
                    if (c == Tile.Spawn) spawns.Add((x, y));
                    if (Tile.IsItem(c)) coins++;
                }

            if (spawns.Count < 2) throw new ArgumentException($"스테이지 {id} 출발점 후보(S)가 2개 미만입니다");
            if (!rows.Any(r => r.Contains(Tile.Goal))) throw new ArgumentException($"스테이지 {id} 에 종점(G)이 없습니다");

            Spawns     = spawns;
            TotalCoins = coins;
        }

        /// <summary>
        /// 한 판(또는 재시작)용 새 맵. 출발점 후보 S 는 빈칸으로 바꾸고 코인은 전부 다시 놓습니다.
        /// </summary>
        public MazeGrid CreateGrid()
        {
            var grid = new MazeGrid(Rows);
            foreach (var (x, y) in Spawns) grid[x, y] = Tile.Empty;
            return grid;
        }

        public StageInfo ToInfo() => new() { Id = Id, Name = Name, Width = Width, Height = Height };
    }

    /// <summary>
    /// 스테이지 목록 (메모리)
    ///
    /// 서버가 켜질 때 DB stages 에서 읽어 와 메모리에 올려 두고 판정에 씁니다.
    /// DB 에 접속하지 못하면 아래 기본 맵(sql/seed.sql 과 같은 내용)으로 돌아갑니다.
    /// </summary>
    public static class StageCatalog
    {
        private static Dictionary<int, Stage> _stages = new();

        public static IEnumerable<Stage> All => _stages.Values.OrderBy(s => s.Id);

        public static Stage? Find(int id) => _stages.TryGetValue(id, out Stage? s) ? s : null;

        public static List<StageInfo> Infos() => All.Select(s => s.ToInfo()).ToList();

        public static void Set(IEnumerable<Stage> stages)
        {
            _stages = stages.ToDictionary(s => s.Id);
        }

        public static void LoadBuiltIn()
        {
            Set(BuiltIn());
            Log.Info($"[스테이지] 기본 맵 {_stages.Count}개를 불러왔습니다");
        }

        /// <summary>sql/seed.sql 의 stages 와 같은 맵. 바꿀 때는 두 곳을 같이 바꿉니다.</summary>
        public static List<Stage> BuiltIn() => new()
        {
            new Stage(1, "첫걸음", new[]
            {
                "#####################",
                "#S....#.....C.....#G#",
                "#.##..#.###.###.#.#.#",
                "#.#C......#...#X#...#",
                "#.#.###.#.#.#.#.###.#",
                "#S..#C..X.....C.....#",
                "###.#.#####.###.#.#.#",
                "#C..#...#...#...#.#.#",
                "#.###.#.#.#.#.###.#.#",
                "#S....#C..#..C..X..S#",
                "#####################",
            }),
            new Stage(2, "가시밭길", new[]
            {
                "#####################",
                "#S..X....C....X...CS#",
                "#.#.#.#####.#.#.###.#",
                "#.#...#..C#.#X#.#...#",
                "#.#####.#.#.#.#.#.###",
                "#C..X...#...X...#..G#",
                "###.#.#######.#####.#",
                "#...#.X..C..#.....X.#",
                "#.#.#.#.###.#.###.#.#",
                "#S#...C...X...C.....#",
                "#####################",
            }),
            new Stage(3, "보석 미로", new[]
            {
                "#####################",
                "#S........D........S#",
                "#.##.#.##X#X##.#.##.#",
                "#.#C.#.#.....#.#.#C.#",
                "#.#..X.#.###.#.X.#..#",
                "#.##.#...#G#...#.##.#",
                "#.D#.###.#.#.###.#D.#",
                "#..#...#.....#...#..#",
                "##.###.###X###.###.##",
                "#S...C.....C.....C.S#",
                "#####################",
            }),
        };
    }
}
