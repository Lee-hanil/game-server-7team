using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 5] Redis Sorted Set — 스테이지별 랭킹
    ///
    ///  키      maze:22220677:rank:stage:{stageId}   (Sorted Set, 학번은 StudentConfig 에서)
    ///  멤버    matchId
    ///  점수    팀 점수 ↓ → 클리어 시간 ↑ → 시도 횟수 ↑ 를 숫자 하나로 합친 값 (클수록 위)
    ///  상세    maze:22220677:match:{matchId}         (Hash: 닉네임, 점수, 시간, 시도)
    ///
    ///  ZADD 로 넣고, ZREVRANK 로 이번 판 순위를, ZREVRANGE 로 상위 10팀을 바로 꺼냅니다.
    ///  MySQL 에서 매번 정렬하는 것보다 빠르고, 판이 쌓여도 log(N) 입니다.
    ///
    ///  원본은 MySQL 입니다. 서버가 켜질 때 MySQL v_rankings 로 Redis 를 다시 채우므로
    ///  Redis 를 비워도(FLUSHALL) 랭킹이 사라지지 않습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class RedisRanking
    {
        private ConnectionMultiplexer? _redis;

        public bool Available => _redis?.IsConnected == true;

        private IDatabase DbRedis => _redis!.GetDatabase();

        /// <summary>다른 프로젝트(같은 팀원의 같은 게임 등)와 키가 겹치지 않게 학번을 붙입니다</summary>
        private static readonly string Prefix = $"maze:{StudentConfig.STUDENT_ID}";

        public static string RankKey(int stageId)  => $"{Prefix}:rank:stage:{stageId}";
        public static string MatchKey(long matchId) => $"{Prefix}:match:{matchId}";

        /// <summary>
        /// 세 기준을 숫자 하나로 합칩니다. 큰 값이 높은 순위입니다.
        ///   팀 점수 × 10^11  +  (99,999,999 - 클리어 시간 ms) × 10^3  +  (999 - 시도 횟수)
        /// 점수가 같으면 시간이 짧을수록, 시간도 같으면 시도가 적을수록 커집니다.
        /// (double 은 정수를 2^53 ≈ 9×10^15 까지 정확히 표현하므로 팀 점수 9만 점까지 안전)
        /// </summary>
        public static double Score(int teamScore, long clearTimeMs, int attempts)
        {
            long time = Math.Clamp(clearTimeMs, 0, 99_999_999);
            long tries = Math.Clamp(attempts, 0, 999);
            return teamScore * 1e11 + (99_999_999 - time) * 1e3 + (999 - tries);
        }

        public async Task InitAsync(RedisSettings cfg)
        {
            var options = new ConfigurationOptions
            {
                EndPoints          = { { cfg.Host, cfg.Port } },
                Password           = string.IsNullOrEmpty(cfg.Password) ? null : cfg.Password,
                AbortOnConnectFail = false,   // 지금 꺼져 있어도 나중에 켜지면 다시 붙습니다
                ConnectTimeout     = 2000,
                SyncTimeout        = 2000,
                AsyncTimeout       = 2000,
            };

            try
            {
                _redis = await ConnectionMultiplexer.ConnectAsync(options);
                if (Available) Log.Good($"[Redis] {cfg.Host}:{cfg.Port} 연결");
                else Log.Warn($"[Redis] {cfg.Host}:{cfg.Port} 에 접속할 수 없습니다. 랭킹은 MySQL 로 조회합니다 (켜지면 자동으로 다시 붙음)");
            }
            catch (Exception ex)
            {
                Log.Warn($"[Redis] 연결 실패 : {ex.Message}. 랭킹은 MySQL 로 조회합니다");
            }
        }

        /// <summary>MySQL 의 클리어 기록 전체로 Redis 랭킹을 다시 만듭니다 (서버 시작 때).</summary>
        public async Task RebuildAsync(IEnumerable<int> stageIds, List<(int StageId, RankEntry Entry)> clears)
        {
            if (!Available) return;

            IDatabase db = DbRedis;
            foreach (int id in stageIds) await db.KeyDeleteAsync(RankKey(id));
            foreach (var (stageId, e) in clears) await AddAsync(stageId, e);

            Log.Info($"[Redis] MySQL 기록 {clears.Count}건으로 랭킹을 다시 채웠습니다");
        }

        public async Task AddAsync(int stageId, RankEntry e)
        {
            IDatabase db = DbRedis;
            await db.HashSetAsync(MatchKey(e.MatchId), new HashEntry[]
            {
                new("nicknames", e.Nicknames),
                new("team_score", e.TeamScore),
                new("clear_time_ms", e.ClearTimeMs),
                new("attempts", e.Attempts),
                new("stage_id", stageId),
            });
            await db.SortedSetAddAsync(RankKey(stageId), e.MatchId, Score(e.TeamScore, e.ClearTimeMs, e.Attempts));
        }

        /// <summary>이번 판 순위 (1부터)와 랭킹에 있는 팀 수</summary>
        public async Task<(int Rank, long Total)> RankOfAsync(int stageId, long matchId)
        {
            IDatabase db = DbRedis;
            long? r = await db.SortedSetRankAsync(RankKey(stageId), matchId, Order.Descending);
            long total = await db.SortedSetLengthAsync(RankKey(stageId));
            return ((int)(r ?? -1) + 1, total);
        }

        /// <summary>상위 n 팀</summary>
        public async Task<List<RankEntry>> TopAsync(int stageId, int n)
        {
            IDatabase db = DbRedis;
            RedisValue[] ids = await db.SortedSetRangeByRankAsync(RankKey(stageId), 0, n - 1, Order.Descending);

            var list = new List<RankEntry>();
            foreach (RedisValue id in ids)
            {
                HashEntry[] h = await db.HashGetAllAsync(MatchKey((long)id));
                var d = h.ToDictionary(x => x.Name.ToString(), x => x.Value);
                list.Add(new RankEntry
                {
                    Rank        = list.Count + 1,
                    MatchId     = (long)id,
                    Nicknames   = d.TryGetValue("nicknames", out var nk) ? nk.ToString() : "?",
                    TeamScore   = d.TryGetValue("team_score", out var ts) ? (int)ts : 0,
                    ClearTimeMs = d.TryGetValue("clear_time_ms", out var ct) ? (long)ct : 0,
                    Attempts    = d.TryGetValue("attempts", out var at) ? (int)at : 0,
                });
            }
            return list;
        }
    }
}
