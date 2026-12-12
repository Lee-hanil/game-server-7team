using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>DB 들을 한 곳에서 꺼내 쓰기 위한 묶음</summary>
    public static class Db
    {
        public static MySqlStore   MySql { get; } = new();
        public static RedisRanking Redis { get; } = new();
        public static MongoLog     Mongo { get; } = new();
    }

    public abstract record SaveJob;
    public sealed record PlayerJoinedJob(int PlayerId, string Nickname, string Ip, DateTime At) : SaveJob;
    public sealed record PlayerLeftJob(int PlayerId, DateTime At) : SaveJob;
    public sealed record MatchEndedJob(MatchRecord Record) : SaveJob;

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 4] 저장 큐 (백그라운드)
    ///
    ///  게임 루프가 DB 저장을 직접 기다리면 그동안 모든 방의 틱이 멈춥니다 (DB 는 수~수십 ms).
    ///  그래서 게임 루프는 Enqueue() 로 "저장할 것" 을 큐에 넣고 바로 다음 틱으로 갑니다.
    ///  백그라운드 작업 하나가 큐에서 하나씩 꺼내 순서대로 저장합니다.
    ///
    ///  한 작업만 꺼내므로 순서가 지켜집니다
    ///  (players INSERT 가 그 사람의 match_results INSERT 보다 항상 먼저).
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class SaveQueue
    {
        private const int MAX_TRIES = 3;

        private static readonly Channel<SaveJob> _queue =
            Channel.CreateUnbounded<SaveJob>(new UnboundedChannelOptions { SingleReader = true });

        private static Task _worker = Task.CompletedTask;
        private static int _saved, _failed;

        public static int Pending => _queue.Reader.Count;
        public static int Saved   => Volatile.Read(ref _saved);
        public static int Failed  => Volatile.Read(ref _failed);

        /// <summary>어느 스레드에서 불러도 됩니다. 기다리지 않고 바로 돌아옵니다.</summary>
        public static void Enqueue(SaveJob job) => _queue.Writer.TryWrite(job);

        public static void Start()
        {
            _worker = Task.Run(RunAsync);
            Log.Good("[저장 큐] 백그라운드 저장 작업 시작");
        }

        /// <summary>서버를 끌 때 남은 작업을 최대 timeout 만큼 기다려 저장합니다.</summary>
        public static async Task FlushAsync(TimeSpan timeout)
        {
            _queue.Writer.TryComplete();
            await Task.WhenAny(_worker, Task.Delay(timeout));
        }

        private static async Task RunAsync()
        {
            await foreach (SaveJob job in _queue.Reader.ReadAllAsync())
            {
                for (int tries = 1; ; tries++)
                {
                    try
                    {
                        await ProcessAsync(job);
                        Interlocked.Increment(ref _saved);
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (tries >= MAX_TRIES)
                        {
                            Interlocked.Increment(ref _failed);
                            Log.Error($"[저장 큐] {job.GetType().Name} 저장 실패 ({tries}번 시도) : {ex.Message}");
                            break;
                        }
                        await Task.Delay(300 * tries);
                    }
                }
            }
        }

        private static async Task ProcessAsync(SaveJob job)
        {
            switch (job)
            {
                case PlayerJoinedJob j:
                    if (Db.MySql.Available) await Db.MySql.InsertPlayerAsync(j.PlayerId, j.Nickname, j.Ip, j.At);
                    break;

                case PlayerLeftJob j:
                    if (Db.MySql.Available) await Db.MySql.MarkPlayerLeftAsync(j.PlayerId, j.At);
                    break;

                case MatchEndedJob m:
                    await SaveMatchAsync(m.Record);
                    break;
            }
        }

        /// <summary>
        /// 판 하나 저장. 단계마다 따로 재시도해서, 예를 들어 MongoDB 가 실패해도
        /// 이미 커밋된 MySQL 을 다시 넣다가 키가 겹치는 일이 없게 했습니다.
        ///   1. MySQL  matches + match_results (트랜잭션)
        ///   2. MongoDB 판 로그 (이동 궤적·코인 획득·사망 위치)
        ///   3. Redis  랭킹 ZADD → 이번 판 순위를 두 명에게 CLEAR_RANK
        /// </summary>
        private static async Task SaveMatchAsync(MatchRecord rec)
        {
            bool mysqlSaved = false;

            if (Db.MySql.Available)
            {
                mysqlSaved = await TryAsync($"MySQL 판 #{rec.MatchId}", () => Db.MySql.SaveMatchAsync(rec));
                if (mysqlSaved)
                    Log.Good($"[저장 큐] MySQL 판 #{rec.MatchId} {rec.Status} 저장 (matches 1행 + match_results {rec.Players.Count}행, 트랜잭션)");
            }

            if (Db.Mongo.Available)
            {
                if (await TryAsync($"MongoDB 판 로그 #{rec.MatchId}", () => Db.Mongo.SaveAsync(rec)))
                    Log.Good($"[저장 큐] MongoDB {MongoLog.COLLECTION} 판 #{rec.MatchId} (이동 {rec.Log.Moves.Count}, " +
                             $"코인 {rec.Log.Pickups.Count}, 사망 {rec.Log.Deaths.Count})");
            }

            if (rec.Status != "CLEAR") return;

            if (!mysqlSaved)
            {
                NotifyRank(rec, saved: false, 0, 0, new List<RankEntry>(),
                           Db.MySql.Available ? "DB 저장에 실패했습니다" : "DB 에 연결되지 않아 기록을 저장하지 않았습니다");
                return;
            }

            // ── Redis 랭킹 갱신 (클리어한 판만) ──
            var entry = new RankEntry
            {
                MatchId = rec.MatchId, Nicknames = rec.Nicknames, TeamScore = rec.TeamScore,
                ClearTimeMs = rec.ClearTimeMs ?? 0, Attempts = rec.Attempts,
            };

            if (Db.Redis.Available)
            {
                try
                {
                    await Db.Redis.AddAsync(rec.StageId, entry);
                    var (rank, total) = await Db.Redis.RankOfAsync(rec.StageId, rec.MatchId);
                    List<RankEntry> top = await Db.Redis.TopAsync(rec.StageId, 10);
                    Log.Good($"[저장 큐] Redis ZADD {RedisRanking.RankKey(rec.StageId)} 판 #{rec.MatchId} → {rank}위 / {total}팀");
                    NotifyRank(rec, saved: true, rank, total, top, "");
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn($"[저장 큐] Redis 랭킹 갱신 실패, MySQL 로 순위를 구합니다 : {ex.Message}");
                }
            }

            // Redis 가 없으면 MySQL v_rankings 로 순위를 구합니다 (다음 서버 시작 때 Redis 를 다시 채움)
            try
            {
                var (r2, t2) = await Db.MySql.RankOfAsync(rec.StageId, rec.TeamScore, rec.ClearTimeMs ?? 0, rec.Attempts, rec.MatchId);
                NotifyRank(rec, saved: true, r2, t2, await Db.MySql.TopAsync(rec.StageId, 10), "Redis 없이 MySQL 로 계산한 순위");
            }
            catch (Exception ex)
            {
                Log.Warn($"[저장 큐] 순위 조회 실패 : {ex.Message}");
                NotifyRank(rec, saved: true, 0, 0, new List<RankEntry>(), "저장은 했지만 순위를 구하지 못했습니다");
            }
        }

        private static async Task<bool> TryAsync(string what, Func<Task> action)
        {
            for (int tries = 1; ; tries++)
            {
                try
                {
                    await action();
                    return true;
                }
                catch (Exception ex)
                {
                    if (tries >= MAX_TRIES)
                    {
                        Interlocked.Increment(ref _failed);
                        Log.Error($"[저장 큐] {what} 저장 실패 ({tries}번 시도) : {ex.Message}");
                        return false;
                    }
                    await Task.Delay(300 * tries);
                }
            }
        }

        /// <summary>저장이 끝난 뒤 이번 판 순위를 두 명에게 알려 줍니다 (CLEAR_RANK)</summary>
        private static void NotifyRank(MatchRecord rec, bool saved, int rank, long total, List<RankEntry> top, string message)
        {
            var packet = new ClearRank
            {
                MatchId     = rec.MatchId,
                StageId     = rec.StageId,
                Rank        = rank,
                TotalRanked = total,
                Saved       = saved,
                Message     = message,
                Top         = top,
            };
            foreach (MatchPlayer p in rec.Players) p.Session?.Send(packet);
        }
    }
}
