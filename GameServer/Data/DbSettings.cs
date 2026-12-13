using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    public class MySqlSettings
    {
        /// <summary>
        /// 기본 DB 이름 (MySQL·MongoDB). 같은 팀원이 같은 게임을 따로 만들어 같은 PC 에서 점검할 수 있으므로
        /// "maze_escape" 처럼 흔한 이름이 겹치지 않게 학번을 붙였습니다. (sql/schema.sql 의 이름과 같아야 함)
        /// </summary>
        public const string DEFAULT_DB = "maze_escape_22220677";

        public string Host     { get; set; } = "localhost";
        public int    Port     { get; set; } = 3306;
        public string Database { get; set; } = DEFAULT_DB;
        public string User     { get; set; } = "root";
        public string Password { get; set; } = "";
    }

    public class RedisSettings
    {
        public string Host     { get; set; } = "127.0.0.1";
        public int    Port     { get; set; } = 6379;
        public string Password { get; set; } = "";
    }

    public class MongoSettings
    {
        public string Host     { get; set; } = "127.0.0.1";
        public int    Port     { get; set; } = 27017;
        public string Database { get; set; } = MySqlSettings.DEFAULT_DB;
        public string User     { get; set; } = "";
        public string Password { get; set; } = "";
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  DB 접속 정보 — GameServer/dbsettings.json
    ///
    ///  비밀번호가 코드나 GitHub 에 들어가지 않도록 파일 하나로 분리했습니다.
    ///  GitHub 에는 dbsettings.example.json 만 올리고, dbsettings.json 은 .gitignore 입니다.
    ///
    ///  찾는 순서
    ///    1. GameServer 프로젝트 폴더(GameServer.csproj 가 있는 곳)의 dbsettings.json
    ///    2. 실행 파일 폴더의 dbsettings.json
    ///    3. 둘 다 없으면 dbsettings.example.json 을 복사해서 dbsettings.json 을 만듭니다
    ///  어느 PC 에서 압축을 풀어도 경로가 맞도록 실행 위치에서 위로 올라가며 찾습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class DbSettings
    {
        public const string FILE_NAME    = "dbsettings.json";
        public const string EXAMPLE_NAME = "dbsettings.example.json";

        public MySqlSettings MySql { get; set; } = new();
        public RedisSettings Redis { get; set; } = new();
        public MongoSettings Mongo { get; set; } = new();

        [JsonIgnore] public string FilePath { get; private set; } = "";

        public static DbSettings Load()
        {
            string dir = ServerPaths.ProjectDir;
            string path = Path.Combine(dir, FILE_NAME);

            if (!File.Exists(path))
            {
                string alt = Path.Combine(AppContext.BaseDirectory, FILE_NAME);
                if (File.Exists(alt))
                {
                    path = alt;
                }
                else
                {
                    string? example = ServerPaths.FindFile(EXAMPLE_NAME);
                    if (example != null)
                    {
                        File.Copy(example, path);
                        Log.Warn($"[DB 설정] {FILE_NAME} 이 없어서 {EXAMPLE_NAME} 을 복사해 만들었습니다 → {path}");
                    }
                }
            }

            DbSettings settings;
            if (File.Exists(path))
            {
                settings = JsonConvert.DeserializeObject<DbSettings>(File.ReadAllText(path, Encoding.UTF8)) ?? new DbSettings();
                Log.Info($"[DB 설정] {path}");
            }
            else
            {
                settings = new DbSettings();
                Log.Warn("[DB 설정] 설정 파일을 찾지 못해 기본값(localhost, root, 비밀번호 없음)을 씁니다");
            }

            settings.FilePath = path;
            return settings;
        }

        /// <summary>콘솔에서 입력받은 MySQL 비밀번호를 dbsettings.json 에 저장합니다 (다른 항목은 그대로).</summary>
        public void SaveMySqlPassword()
        {
            try
            {
                JObject root = File.Exists(FilePath)
                    ? JObject.Parse(File.ReadAllText(FilePath, Encoding.UTF8))
                    : JObject.FromObject(this);

                if (root["MySql"] is not JObject mysql) root["MySql"] = mysql = new JObject();
                mysql["Password"] = MySql.Password;
                mysql["User"]     = MySql.User;

                File.WriteAllText(FilePath, root.ToString(Formatting.Indented), new UTF8Encoding(false));
                Log.Info($"[DB 설정] 비밀번호를 {FilePath} 에 저장했습니다 (GitHub 에는 올라가지 않음)");
            }
            catch (Exception ex)
            {
                Log.Warn($"[DB 설정] 저장 실패 : {ex.Message}");
            }
        }
    }

    /// <summary>실행 위치가 어디든 프로젝트 폴더와 sql 폴더를 찾아 줍니다.</summary>
    public static class ServerPaths
    {
        private static string? _projectDir;

        /// <summary>GameServer.csproj 가 있는 폴더. 못 찾으면 실행 파일 폴더.</summary>
        public static string ProjectDir => _projectDir ??=
            FindDirUp(AppContext.BaseDirectory, d => File.Exists(Path.Combine(d, "GameServer.csproj")))
            ?? FindDirUp(Directory.GetCurrentDirectory(), d => File.Exists(Path.Combine(d, "GameServer.csproj")))
            ?? AppContext.BaseDirectory;

        /// <summary>sql/schema.sql 이 있는 sql 폴더</summary>
        public static string? SqlDir
        {
            get
            {
                string? root = FindDirUp(AppContext.BaseDirectory, d => File.Exists(Path.Combine(d, "sql", "schema.sql")))
                            ?? FindDirUp(ProjectDir, d => File.Exists(Path.Combine(d, "sql", "schema.sql")));
                return root == null ? null : Path.Combine(root, "sql");
            }
        }

        /// <summary>프로젝트 폴더 → 실행 파일 폴더 순으로 파일을 찾습니다.</summary>
        public static string? FindFile(string name)
        {
            foreach (string dir in new[] { ProjectDir, AppContext.BaseDirectory })
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static string? FindDirUp(string start, Func<string, bool> match)
        {
            var d = new DirectoryInfo(start);
            while (d != null)
            {
                if (match(d.FullName)) return d.FullName;
                d = d.Parent;
            }
            return null;
        }
    }
}
