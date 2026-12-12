using System;
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 6] MongoDB — 판 로그
    ///
    ///  컬렉션 match_logs, 판 하나 = 문서 하나 (_id = matchId)
    ///    moves   : 이동 궤적 (한 칸 움직일 때마다 t, 시도, 누가, x, y)
    ///    spawns  : 시도마다 두 명의 출발 위치 (궤적을 다시 그릴 때 시작점)
    ///    pickups : 코인 획득 (ERD 의 item_pickups 테이블을 여기로 옮김)
    ///    deaths  : 사망 위치
    ///
    ///  판마다 이동 수가 다르고(수십~수백 건) 나중에 "어디서 많이 죽나" 처럼
    ///  모양이 자유로운 분석에 쓰므로, 표(MySQL) 대신 문서 하나에 배열로 넣었습니다.
    ///  게임 중에는 메모리에 쌓기만 하고 판이 끝날 때 저장 큐가 한 번에 넣습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class MongoLog
    {
        public const string COLLECTION = "match_logs";

        private IMongoCollection<BsonDocument>? _logs;

        public bool Available { get; private set; }

        public async Task InitAsync(MongoSettings cfg)
        {
            try
            {
                string auth = string.IsNullOrEmpty(cfg.User)
                    ? ""
                    : $"{Uri.EscapeDataString(cfg.User)}:{Uri.EscapeDataString(cfg.Password)}@";

                MongoClientSettings settings = MongoClientSettings.FromConnectionString($"mongodb://{auth}{cfg.Host}:{cfg.Port}");
                settings.ServerSelectionTimeout = TimeSpan.FromSeconds(2);
                settings.ConnectTimeout         = TimeSpan.FromSeconds(2);

                IMongoDatabase db = new MongoClient(settings).GetDatabase(cfg.Database);
                await db.RunCommandAsync((Command<BsonDocument>)"{ ping: 1 }");

                _logs = db.GetCollection<BsonDocument>(COLLECTION);
                await _logs.Indexes.CreateManyAsync(new[]
                {
                    new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("stageId").Descending("endedAt")),
                    new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("players.playerId")),
                });

                Available = true;
                Log.Good($"[MongoDB] {cfg.Host}:{cfg.Port}/{cfg.Database}.{COLLECTION} 연결");
            }
            catch (Exception ex)
            {
                Log.Warn($"[MongoDB] {cfg.Host}:{cfg.Port} 에 접속할 수 없습니다. 판 로그는 저장하지 않습니다 ({ex.GetType().Name})");
            }
        }

        /// <summary>판 로그 문서 하나를 넣습니다. _id 가 matchId 라 다시 시도해도 중복되지 않습니다.</summary>
        public async Task SaveAsync(MatchRecord m)
        {
            if (_logs == null) return;

            var doc = new BsonDocument
            {
                { "_id",         m.MatchId },
                { "stageId",     m.StageId },
                { "stageName",   m.StageName },
                { "roomCode",    m.RoomCode },
                { "status",      m.Status },
                { "attempts",    m.Attempts },
                { "startedAt",   m.StartedAt.ToUniversalTime() },
                { "endedAt",     m.EndedAt.ToUniversalTime() },
                { "clearTimeMs", m.ClearTimeMs.HasValue ? (BsonValue)m.ClearTimeMs.Value : BsonNull.Value },
                { "teamScore",   m.TeamScore },
                { "players", new BsonArray(m.Players.Select(p => new BsonDocument
                    {
                        { "playerId", p.PlayerId }, { "nickname", p.Nickname },
                        { "coins", p.Coins }, { "score", p.Score }, { "deaths", p.Deaths },
                    })) },
                { "spawns", new BsonArray(m.Log.Spawns.Select(s => new BsonDocument
                    {
                        { "attempt", s.Attempt }, { "playerId", s.PlayerId }, { "x", s.X }, { "y", s.Y },
                    })) },
                { "moves", new BsonArray(m.Log.Moves.Select(v => new BsonDocument
                    {
                        { "t", v.T }, { "attempt", v.Attempt }, { "playerId", v.PlayerId }, { "x", v.X }, { "y", v.Y },
                    })) },
                { "pickups", new BsonArray(m.Log.Pickups.Select(p => new BsonDocument
                    {
                        { "t", p.T }, { "attempt", p.Attempt }, { "playerId", p.PlayerId },
                        { "itemTypeId", p.ItemTypeId }, { "itemCode", p.ItemCode }, { "score", p.Score },
                        { "x", p.X }, { "y", p.Y }, { "pickedAt", p.PickedAt.ToUniversalTime() },
                    })) },
                { "deaths", new BsonArray(m.Log.Deaths.Select(d => new BsonDocument
                    {
                        { "t", d.T }, { "attempt", d.Attempt }, { "playerId", d.PlayerId },
                        { "x", d.X }, { "y", d.Y }, { "diedAt", d.DiedAt.ToUniversalTime() },
                    })) },
                { "summary", new BsonDocument
                    {
                        { "moveCount", m.Log.Moves.Count }, { "pickupCount", m.Log.Pickups.Count }, { "deathCount", m.Log.Deaths.Count },
                    } },
            };

            await _logs.ReplaceOneAsync(
                Builders<BsonDocument>.Filter.Eq("_id", m.MatchId), doc, new ReplaceOptions { IsUpsert = true });
        }
    }
}
