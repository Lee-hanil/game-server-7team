using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>
    /// 접속 중인 닉네임 목록 (메모리)
    ///
    /// 닉네임은 이번 접속에만 쓰는 1회성이라, 지금 접속해 있는 사람끼리만 겹치지 않으면 됩니다.
    /// TryAdd 는 원자적이라 두 명이 같은 닉네임을 동시에 요청해도 한 명만 성공합니다.
    /// </summary>
    public static class NicknameRegistry
    {
        public const int MIN_LEN = 2;
        public const int MAX_LEN = 12;

        private static readonly ConcurrentDictionary<string, ClientSession> _active =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>2~12자, 한글·영문·숫자·밑줄만</summary>
        public static bool IsValid(string nickname)
        {
            if (nickname.Length < MIN_LEN || nickname.Length > MAX_LEN) return false;
            foreach (char c in nickname)
            {
                bool hangul = c >= '가' && c <= '힣';
                bool ascii  = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
                if (!hangul && !ascii) return false;
            }
            return true;
        }

        public static bool TryRegister(string nickname, ClientSession session) => _active.TryAdd(nickname, session);

        public static void Release(string nickname, ClientSession session)
        {
            // 내 것일 때만 지웁니다 (같은 이름을 다른 사람이 새로 쓰는 중일 수 있으므로)
            _active.TryRemove(new System.Collections.Generic.KeyValuePair<string, ClientSession>(nickname, session));
        }
    }

    /// <summary>playerId · matchId 발급. DB 가 붙으면 DB 의 마지막 번호 다음부터 이어서 발급합니다.</summary>
    public static class Ids
    {
        private static int  _player;
        private static long _match;

        public static void Seed(int lastPlayerId, long lastMatchId)
        {
            _player = lastPlayerId;
            _match  = lastMatchId;
        }

        public static int  NextPlayerId() => Interlocked.Increment(ref _player);
        public static long NextMatchId()  => Interlocked.Increment(ref _match);
    }

    /// <summary>로비 처리 (닉네임 등록, 랭킹 조회)</summary>
    public static class Lobby
    {
        public static Task HandleNicknameAsync(ClientSession session, NicknameReq req)
        {
            if (session.IsLoggedIn)
            {
                session.Send(new ErrorPacket { Message = "이미 닉네임을 정했습니다" });
                return Task.CompletedTask;
            }

            string nickname = (req.Nickname ?? "").Trim();

            if (!NicknameRegistry.IsValid(nickname))
            {
                session.Send(new NicknameFail { Reason = FailReason.INVALID });
                return Task.CompletedTask;
            }

            if (!NicknameRegistry.TryRegister(nickname, session))
            {
                session.Send(new NicknameFail { Reason = FailReason.DUPLICATE });
                return Task.CompletedTask;
            }

            int playerId = Ids.NextPlayerId();
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

            session.Login(playerId, nickname, token);
            GameServer.Instance.RegisterPlayer(session);

            // 접속 기록은 저장 큐에 넣기만 하고 기다리지 않습니다
            SaveQueue.Enqueue(new PlayerJoinedJob(playerId, nickname, session.RemoteIp, DateTime.Now));

            // NICKNAME_OK 를 보낸 뒤부터 이 세션은 다른 알림을 받을 수 있습니다.
            session.Send(new NicknameOk
            {
                PlayerId = playerId,
                Nickname = nickname,
                UdpToken = token,
                Stages   = StageCatalog.Infos(),
            });

            Log.Good($"[닉네임] {session.Tag} 등록 ({session.RemoteIp})");
            return Task.CompletedTask;
        }

        /// <summary>
        /// 스테이지 상위 10팀. Redis Sorted Set 에서 먼저 읽고, Redis 가 없으면 MySQL v_rankings 로 읽습니다.
        /// DB 를 기다리는 동안 이 연결의 다음 패킷 처리만 늦어지고 게임 루프는 멈추지 않습니다.
        /// </summary>
        public static async Task HandleRankingAsync(ClientSession session, int stageId)
        {
            Stage? stage = StageCatalog.Find(stageId);
            var packet = new Ranking { StageId = stageId, StageName = stage?.Name ?? "?", Source = "none" };

            if (Db.Redis.Available)
            {
                try
                {
                    packet.Entries = await Db.Redis.TopAsync(stageId, 10);
                    packet.Source  = "redis";
                    session.Send(packet);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn($"[랭킹] Redis 조회 실패 : {ex.Message}");
                }
            }

            if (Db.MySql.Available)
            {
                try
                {
                    packet.Entries = await Db.MySql.TopAsync(stageId, 10);
                    packet.Source  = "mysql";
                }
                catch (Exception ex)
                {
                    Log.Warn($"[랭킹] MySQL 조회 실패 : {ex.Message}");
                }
            }

            session.Send(packet);
        }
    }
}
