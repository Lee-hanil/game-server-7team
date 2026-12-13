using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using MySqlConnector;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 4] MySQL
    ///
    ///  - 서버 시작 : DB 가 없으면 sql/schema.sql·seed.sql 실행, 비정상 종료 흔적 정리,
    ///                stages·item_types 를 메모리로 올림
    ///  - 접속·종료 : players 한 행 INSERT / left_at UPDATE
    ///  - 판 종료   : matches + match_results 를 트랜잭션 하나로 저장 (SaveMatchAsync)
    ///
    ///  게임 루프는 이 클래스를 직접 부르지 않습니다. 저장 큐(SaveQueue)의 백그라운드 작업이 부릅니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class MySqlStore
    {
        private MySqlSettings _cfg = new();

        public bool Available { get; private set; }

        private string ConnectionString(bool withDatabase) => new MySqlConnectionStringBuilder
        {
            Server                   = _cfg.Host,
            Port                     = (uint)_cfg.Port,
            UserID                   = _cfg.User,
            Password                 = _cfg.Password,
            Database                 = withDatabase ? _cfg.Database : "",
            ConnectionTimeout        = 3,
            AllowPublicKeyRetrieval  = true,   // MySQL 8 기본 인증(caching_sha2_password) 을 SSL 없이 쓸 때 필요
            CharacterSet             = "utf8mb4",
        }.ConnectionString;

        private async Task<MySqlConnection> OpenAsync()
        {
            var conn = new MySqlConnection(ConnectionString(true));
            await conn.OpenAsync();
            return conn;
        }

        // ═══════════════════════════════════════
        // 서버 시작
        // ═══════════════════════════════════════
        public async Task InitAsync(DbSettings settings)
        {
            _cfg = settings.MySql;

            if (!await ConnectServerAsync(settings)) return;

            try
            {
                await EnsureSchemaAsync();

                await using MySqlConnection conn = await OpenAsync();

                // 서버가 비정상 종료됐다면 접속 중(left_at NULL)으로 남은 행이 있습니다. 지금 시각으로 닫습니다.
                int fixedRows = await ExecAsync(conn, "UPDATE players SET left_at = NOW(3) WHERE left_at IS NULL");
                if (fixedRows > 0) Log.Warn($"[MySQL] 지난 실행에서 닫히지 않은 접속 기록 {fixedRows}건을 정리했습니다");

                await LoadStagesAsync(conn);
                await LoadItemTypesAsync(conn);

                int  lastPlayer = Convert.ToInt32(await ScalarAsync(conn, "SELECT COALESCE(MAX(id), 0) FROM players"));
                long lastMatch  = Convert.ToInt64(await ScalarAsync(conn, "SELECT COALESCE(MAX(id), 0) FROM matches"));
                Ids.Seed(lastPlayer, lastMatch);

                Available = true;
                Log.Good($"[MySQL] {_cfg.Host}:{_cfg.Port}/{_cfg.Database} 연결 (다음 playerId {lastPlayer + 1}, matchId {lastMatch + 1})");
            }
            catch (Exception ex)
            {
                Log.Error($"[MySQL] 초기화 실패 : {ex.Message}");
                Log.Warn("[MySQL] DB 없이 실행합니다 (기본 맵 사용, 판 결과 저장 안 함)");
            }
        }

        /// <summary>
        /// MySQL 서버에 접속해 봅니다. 비밀번호가 틀렸으면 콘솔에서 물어보고 dbsettings.json 에 저장합니다.
        /// 교수님 PC 처럼 비밀번호가 다른 환경에서도 파일을 고치지 않고 바로 실행할 수 있게 하려는 것입니다.
        /// </summary>
        private async Task<bool> ConnectServerAsync(DbSettings settings)
        {
            for (int tries = 0; ; tries++)
            {
                try
                {
                    await using var conn = new MySqlConnection(ConnectionString(false));
                    await conn.OpenAsync();
                    if (tries > 0) settings.SaveMySqlPassword();
                    return true;
                }
                catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.AccessDenied && !Console.IsInputRedirected && tries < 3)
                {
                    Log.Warn($"[MySQL] {_cfg.User}@{_cfg.Host} 로그인 실패 ({ex.Message})");
                    Console.Write($"  MySQL '{_cfg.User}' 비밀번호를 입력하세요 (그냥 엔터 = DB 없이 실행) : ");
                    string pw = ReadPassword();
                    if (pw.Length == 0) break;
                    _cfg.Password = pw;
                }
                catch (Exception ex)
                {
                    Log.Warn($"[MySQL] {_cfg.Host}:{_cfg.Port} 에 접속할 수 없습니다 : {ex.Message}");
                    break;
                }
            }

            Log.Warn("[MySQL] DB 없이 실행합니다 (기본 맵 사용, 판 결과 저장 안 함)");
            return false;
        }

        private static string ReadPassword()
        {
            var sb = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo k = Console.ReadKey(intercept: true);
                if (k.Key == ConsoleKey.Enter) break;
                if (k.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0) { sb.Length--; Console.Write("\b \b"); }
                    continue;
                }
                if (k.KeyChar != '\0') { sb.Append(k.KeyChar); Console.Write('*'); }
            }
            Console.WriteLine();
            return sb.ToString();
        }

        /// <summary>DB 가 없으면 sql/schema.sql 을, stages 가 비어 있으면 sql/seed.sql 을 실행합니다.</summary>
        private async Task EnsureSchemaAsync()
        {
            await using var conn = new MySqlConnection(ConnectionString(false));
            await conn.OpenAsync();

            object? exists;
            await using (var cmd = new MySqlCommand("SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @db", conn))
            {
                cmd.Parameters.AddWithValue("@db", _cfg.Database);
                exists = await cmd.ExecuteScalarAsync();
            }

            if (exists == null)
            {
                Log.Warn($"[MySQL] '{_cfg.Database}' DB 가 없어서 sql/schema.sql, sql/seed.sql 을 실행합니다");
                await RunScriptAsync(conn, "schema.sql");
                await RunScriptAsync(conn, "seed.sql");
                return;
            }

            await conn.ChangeDatabaseAsync(_cfg.Database);

            // 예전 버전 스키마(캐릭터 2개 방식)면 테이블을 새로 만듭니다. 이전 기록은 지워집니다.
            long newColumns = Convert.ToInt64(await ScalarAsync(conn,
                "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                "AND ((TABLE_NAME = 'stages' AND COLUMN_NAME = 'step_ms') OR (TABLE_NAME = 'match_results' AND COLUMN_NAME = 'turns_count'))"));
            if (newColumns < 2)
            {
                Log.Warn($"[MySQL] '{_cfg.Database}' 가 예전 버전 스키마라서 sql/schema.sql, sql/seed.sql 로 다시 만듭니다 (이전 기록 삭제)");
                await RunScriptAsync(conn, "schema.sql");
                await RunScriptAsync(conn, "seed.sql");
                return;
            }

            long stages = Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM stages"));
            if (stages == 0)
            {
                Log.Warn("[MySQL] stages 가 비어 있어서 sql/seed.sql 을 실행합니다");
                await RunScriptAsync(conn, "seed.sql");
            }
        }

        /// <summary>
        /// sql 폴더의 스크립트를 실행합니다. 스크립트는 기본 DB 이름(MySqlSettings.DEFAULT_DB)으로 적혀 있으므로
        /// dbsettings.json 에서 다른 DB 이름을 쓰면 그 이름으로 바꿔서 실행합니다.
        /// </summary>
        private async Task RunScriptAsync(MySqlConnection conn, string fileName)
        {
            string? dir = ServerPaths.SqlDir;
            if (dir == null) throw new FileNotFoundException("sql 폴더(sql/schema.sql)를 찾지 못했습니다");

            string sql = await File.ReadAllTextAsync(Path.Combine(dir, fileName), Encoding.UTF8);
            if (_cfg.Database != MySqlSettings.DEFAULT_DB)
            {
                // DB 이름은 SQL 에 그대로 들어가므로 영문·숫자·밑줄만 허용합니다
                if (!System.Text.RegularExpressions.Regex.IsMatch(_cfg.Database, "^[A-Za-z0-9_]{1,64}$"))
                    throw new InvalidOperationException($"DB 이름 '{_cfg.Database}' 에는 영문·숫자·밑줄만 쓸 수 있습니다");
                sql = sql.Replace(MySqlSettings.DEFAULT_DB, _cfg.Database);
            }
            await using var cmd = new MySqlCommand(sql, conn);   // 여러 문장을 한 번에 실행
            await cmd.ExecuteNonQueryAsync();
            Log.Good($"[MySQL] {fileName} 실행 완료");
        }

        private static async Task LoadStagesAsync(MySqlConnection conn)
        {
            var stages = new List<Stage>();
            await using var cmd = new MySqlCommand("SELECT id, name, step_ms, map_data FROM stages ORDER BY id", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int id = r.GetInt32(0);
                try
                {
                    var rows = JArray.Parse(r.GetString(3)).ToObject<List<string>>()!;
                    stages.Add(new Stage(id, r.GetString(1), r.GetInt32(2), rows));
                }
                catch (Exception ex)
                {
                    Log.Warn($"[MySQL] stages {id} 맵이 잘못돼서 건너뜁니다 : {ex.Message}");
                }
            }

            if (stages.Count == 0)
            {
                Log.Warn("[MySQL] 쓸 수 있는 스테이지가 없어 기본 맵을 씁니다");
                return;
            }
            StageCatalog.Set(stages);
            Log.Info($"[MySQL] stages {stages.Count}개를 메모리로 불러왔습니다");
        }

        private static async Task LoadItemTypesAsync(MySqlConnection conn)
        {
            var items = new List<ItemType>();
            await using var cmd = new MySqlCommand("SELECT id, code, name, score, tile FROM item_types", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(new ItemType
                {
                    Id = r.GetInt32(0), Code = r.GetString(1), Name = r.GetString(2), Score = r.GetInt32(3), Tile = r.GetString(4)[0],
                });
            }
            if (items.Count > 0) ItemCatalog.Set(items);
            Log.Info($"[MySQL] item_types {items.Count}개 : {string.Join(", ", items.ConvertAll(i => $"{i.Tile}={i.Name} {i.Score}점"))}");
        }

        // ═══════════════════════════════════════
        // 접속 기록
        // ═══════════════════════════════════════
        public async Task InsertPlayerAsync(int id, string nickname, string ip, DateTime joinedAt)
        {
            await using MySqlConnection conn = await OpenAsync();
            await using var cmd = new MySqlCommand(
                "INSERT INTO players (id, nickname, ip, joined_at) VALUES (@id, @nick, @ip, @at)", conn);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@nick", nickname);
            cmd.Parameters.AddWithValue("@ip", ip);
            cmd.Parameters.AddWithValue("@at", joinedAt);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task MarkPlayerLeftAsync(int id, DateTime leftAt)
        {
            await using MySqlConnection conn = await OpenAsync();
            await using var cmd = new MySqlCommand("UPDATE players SET left_at = @at WHERE id = @id AND left_at IS NULL", conn);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@at", leftAt);
            await cmd.ExecuteNonQueryAsync();
        }

        // ═══════════════════════════════════════
        // 판 결과 저장 — 트랜잭션
        //
        //   matches 한 행 + match_results 두 행을 "모두 저장되거나, 하나도 저장되지 않거나" 로 묶습니다.
        //   중간에 실패하면 Rollback 해서 결과 없는 판(또는 판 없는 결과)이 남지 않습니다.
        // ═══════════════════════════════════════
        public async Task SaveMatchAsync(MatchRecord m)
        {
            await using MySqlConnection conn = await OpenAsync();
            await using MySqlTransaction tx = await conn.BeginTransactionAsync();

            try
            {
                await using (var cmd = new MySqlCommand(
                    "INSERT INTO matches (id, stage_id, room_code, status, attempt_count, started_at, ended_at, clear_time_ms, team_score) " +
                    "VALUES (@id, @stage, @code, @status, @attempts, @started, @ended, @clearMs, @score)", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@id",       m.MatchId);
                    cmd.Parameters.AddWithValue("@stage",    m.StageId);
                    cmd.Parameters.AddWithValue("@code",     m.RoomCode);
                    cmd.Parameters.AddWithValue("@status",   m.Status);
                    cmd.Parameters.AddWithValue("@attempts", m.Attempts);
                    cmd.Parameters.AddWithValue("@started",  m.StartedAt);
                    cmd.Parameters.AddWithValue("@ended",    m.EndedAt);
                    cmd.Parameters.AddWithValue("@clearMs",  (object?)m.ClearTimeMs ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@score",    m.TeamScore);
                    await cmd.ExecuteNonQueryAsync();
                }

                foreach (MatchPlayer p in m.Players)
                {
                    await using var cmd = new MySqlCommand(
                        "INSERT INTO match_results (match_id, player_id, control_keys, coins_collected, deaths_count, turns_count, score) " +
                        "VALUES (@match, @player, @keys, @coins, @deaths, @turns, @score)", conn, tx);
                    cmd.Parameters.AddWithValue("@match",  m.MatchId);
                    cmd.Parameters.AddWithValue("@player", p.PlayerId);
                    cmd.Parameters.AddWithValue("@keys",   p.Keys);
                    cmd.Parameters.AddWithValue("@coins",  p.Coins);
                    cmd.Parameters.AddWithValue("@deaths", p.Deaths);
                    cmd.Parameters.AddWithValue("@turns",  p.Turns);
                    cmd.Parameters.AddWithValue("@score",  p.Score);
                    await cmd.ExecuteNonQueryAsync();
                }

                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        // ═══════════════════════════════════════
        // 랭킹 (v_rankings 뷰) — Redis 를 다시 채울 때, Redis 가 없을 때 씁니다
        // ═══════════════════════════════════════
        private const string RANK_ORDER = "ORDER BY team_score DESC, clear_time_ms ASC, attempt_count ASC, match_id ASC";

        public async Task<List<RankEntry>> TopAsync(int stageId, int limit)
        {
            await using MySqlConnection conn = await OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT match_id, nicknames, team_score, clear_time_ms, attempt_count FROM v_rankings " +
                $"WHERE stage_id = @s {RANK_ORDER} LIMIT @n", conn);
            cmd.Parameters.AddWithValue("@s", stageId);
            cmd.Parameters.AddWithValue("@n", limit);

            var list = new List<RankEntry>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                list.Add(new RankEntry
                {
                    Rank        = list.Count + 1,
                    MatchId     = r.GetInt64(0),
                    Nicknames   = r.GetString(1),
                    TeamScore   = r.GetInt32(2),
                    ClearTimeMs = r.GetInt64(3),
                    Attempts    = r.GetInt32(4),
                });
            }
            return list;
        }

        /// <summary>이 판보다 앞선 팀 수 + 1 = 순위</summary>
        public async Task<(int Rank, long Total)> RankOfAsync(int stageId, int teamScore, long clearTimeMs, int attempts, long matchId)
        {
            await using MySqlConnection conn = await OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT " +
                " (SELECT COUNT(*) FROM v_rankings WHERE stage_id = @s AND (team_score > @t OR (team_score = @t AND " +
                "   (clear_time_ms < @c OR (clear_time_ms = @c AND (attempt_count < @a OR (attempt_count = @a AND match_id < @m))))))) + 1, " +
                " (SELECT COUNT(*) FROM v_rankings WHERE stage_id = @s)", conn);
            cmd.Parameters.AddWithValue("@s", stageId);
            cmd.Parameters.AddWithValue("@t", teamScore);
            cmd.Parameters.AddWithValue("@c", clearTimeMs);
            cmd.Parameters.AddWithValue("@a", attempts);
            cmd.Parameters.AddWithValue("@m", matchId);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            return (Convert.ToInt32(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)));
        }

        /// <summary>Redis 를 다시 채울 때 쓰는 스테이지별 클리어 기록 전체</summary>
        public async Task<List<(int StageId, RankEntry Entry)>> AllClearsAsync()
        {
            await using MySqlConnection conn = await OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT stage_id, match_id, nicknames, team_score, clear_time_ms, attempt_count FROM v_rankings", conn);
            var list = new List<(int, RankEntry)>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                list.Add((r.GetInt32(0), new RankEntry
                {
                    MatchId = r.GetInt64(1), Nicknames = r.GetString(2), TeamScore = r.GetInt32(3),
                    ClearTimeMs = r.GetInt64(4), Attempts = r.GetInt32(5),
                }));
            }
            return list;
        }

        // ═══════════════════════════════════════
        private static async Task<int> ExecAsync(MySqlConnection conn, string sql)
        {
            await using var cmd = new MySqlCommand(sql, conn);
            return await cmd.ExecuteNonQueryAsync();
        }

        private static async Task<object?> ScalarAsync(MySqlConnection conn, string sql)
        {
            await using var cmd = new MySqlCommand(sql, conn);
            return await cmd.ExecuteScalarAsync();
        }
    }
}
