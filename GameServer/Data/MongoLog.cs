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
    ///  컬렉션 match_logs, 판 하나 = 문서 하나 (matchId + startedAt 으로 찾음, _id 는 MongoDB 가 정함)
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
                    new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("matchId").Ascending("startedAt")),
                });

                Available = true;
                Log.Good($"[MongoDB] {cfg.Host}:{cfg.Port}/{cfg.Database}.{COLLECTION} 연결");
            }
            catch (Exception ex)
            {
                Log.Warn($"[MongoDB] {cfg.Host}:{cfg.Port} 에 접속할 수 없습니다. 판 로그는 저장하지 않습니다 ({ex.GetType().Name})");
            }
        }

        /// <summary>
        /// 판 로그 문서 하나를 넣습니다. (matchId, startedAt) 으로 찾아 덮어쓰므로 저장 큐가 다시 시도해도 중복되지 않고,
        /// MySQL DB 를 새로 만들어 판 번호가 1 부터 다시 시작돼도 예전 판 로그를 덮어쓰지 않습니다.
        /// </summary>
        public async Task SaveAsync(MatchRecord m)
        {
            if (_logs == null) return;

            var doc = new BsonDocument
            {
                { "matchId",     m.MatchId },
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
                        { "playerId", p.PlayerId }, { "nickname", p.Nickname }, { "keys", p.Keys },
                        { "coins", p.Coins }, { "score", p.Score }, { "deaths", p.Deaths }, { "turns", p.Turns },
                    })) },
                // 시도마다 출발 위치
                { "starts", new BsonArray(m.Log.Starts.Select(s => new BsonDocument
                    {
                        { "attempt", s.Attempt }, { "x", s.X }, { "y", s.Y },
                    })) },
                // 이동 궤적 : 캐릭터가 한 칸 나아갈 때마다 (그때 방향과 방향을 정한 사람)
                { "moves", new BsonArray(m.Log.Moves.Select(v => new BsonDocument
                    {
                        { "t", v.T }, { "attempt", v.Attempt }, { "steeredBy", v.SteeredBy }, { "dir", v.Dir },
                        { "x", v.X }, { "y", v.Y },
                    })) },
                // 방향 입력 : 받아 준 것(OK)과 거부한 것(FOREIGN_KEY, TOO_FAST) — 치팅 의심 기록으로도 씁니다
                { "inputs", new BsonArray(m.Log.Inputs.Select(i => new BsonDocument
                    {
                        { "t", i.T }, { "attempt", i.Attempt }, { "playerId", i.PlayerId }, { "seq", i.Seq },
                        { "dir", i.Dir }, { "result", i.Result },
                    })) },
                // 코인 획득 (ERD 의 item_pickups 를 옮긴 것)
                { "pickups", new BsonArray(m.Log.Pickups.Select(p => new BsonDocument
                    {
                        { "t", p.T }, { "attempt", p.Attempt }, { "playerId", p.PlayerId },
                        { "itemTypeId", p.ItemTypeId }, { "itemCode", p.ItemCode }, { "score", p.Score },
                        { "x", p.X }, { "y", p.Y }, { "pickedAt", p.PickedAt.ToUniversalTime() },
                    })) },
                // 사망 위치 : 부딪힌 칸, 원인, 그때 방향을 정한 사람
                { "deaths", new BsonArray(m.Log.Deaths.Select(d => new BsonDocument
                    {
                        { "t", d.T }, { "attempt", d.Attempt }, { "steeredBy", d.SteeredBy }, { "cause", d.Cause },
                        { "x", d.X }, { "y", d.Y }, { "diedAt", d.DiedAt.ToUniversalTime() },
                    })) },
                { "summary", new BsonDocument
                    {
                        { "moveCount", m.Log.Moves.Count }, { "inputCount", m.Log.Inputs.Count },
                        { "rejectedInputs", m.Log.RejectedCount },
                        { "pickupCount", m.Log.Pickups.Count }, { "deathCount", m.Log.Deaths.Count },
                    } },
            };

            await _logs.ReplaceOneAsync(
                Builders<BsonDocument>.Filter.And(
                    Builders<BsonDocument>.Filter.Eq("matchId", m.MatchId),
                    Builders<BsonDocument>.Filter.Eq("startedAt", m.StartedAt.ToUniversalTime())),
                doc, new ReplaceOptions { IsUpsert = true });
        }
    }
}
