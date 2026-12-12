using System.Collections.Generic;
using System.Linq;

namespace MazeEscape
{
    /// <summary>아이템 종류 (DB item_types 한 행)</summary>
    public class ItemType
    {
        public int    Id    { get; init; }
        public string Code  { get; init; } = "";
        public string Name  { get; init; } = "";
        public int    Score { get; init; }
        /// <summary>맵에서 이 아이템을 나타내는 문자</summary>
        public char   Tile  { get; init; }
    }

    /// <summary>
    /// 아이템 종류 목록 (메모리). 코인 하나의 점수는 여기(item_types.score)를 따릅니다.
    /// 서버가 켜질 때 DB 에서 읽고, DB 가 없으면 기본값(sql/seed.sql 과 같은 값)을 씁니다.
    /// </summary>
    public static class ItemCatalog
    {
        private static Dictionary<char, ItemType> _byTile = new();

        public static ItemType? FindByTile(char tile) => _byTile.TryGetValue(tile, out ItemType? t) ? t : null;

        public static Dictionary<string, int> Scores() => _byTile.Values.ToDictionary(t => t.Tile.ToString(), t => t.Score);

        public static void Set(IEnumerable<ItemType> items) => _byTile = items.ToDictionary(t => t.Tile);

        public static void LoadBuiltIn() => Set(BuiltIn());

        public static List<ItemType> BuiltIn() => new()
        {
            new ItemType { Id = 1, Code = "COIN", Name = "코인", Score = 10, Tile = Tile.Coin },
            new ItemType { Id = 2, Code = "GEM",  Name = "보석", Score = 50, Tile = Tile.Gem  },
        };
    }
}
