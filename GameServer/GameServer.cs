using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  게임 서버 본체
    ///
    ///  TCP  닉네임 · 방 · 게임 이벤트 (코인/사망/도착/클리어)
    ///  UDP  이동 입력 · 위치 동기화
    ///  게임 루프 스레드 하나가 모든 방의 판정을 합니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class GameServer
    {
        public static GameServer Instance { get; private set; } = null!;

        public GameLoop  Loop { get; } = new GameLoop();
        public UdpServer Udp  { get; } = new UdpServer();

        private Socket? _listenSocket;
        private readonly Stopwatch _uptime = new();
        private readonly CancellationTokenSource _shutdown = new();

        /// <summary>TCP 연결 전체 (닉네임 전 포함)</summary>
        private readonly ConcurrentDictionary<int, ClientSession> _connections = new();

        /// <summary>닉네임 등록을 마친 사람 (playerId → 세션)</summary>
        private readonly ConcurrentDictionary<int, ClientSession> _players = new();

        public GameServer()
        {
            Instance = this;
        }

        // ═══════════════════════════════════════
        // 시작
        // ═══════════════════════════════════════
        public async Task StartAsync()
        {
            _uptime.Start();

            // DB 가 없어도 게임은 돌아가도록 기본 맵을 먼저 올려 두고, DB 에 접속되면 DB 내용으로 바꿉니다.
            StageCatalog.LoadBuiltIn();
            ItemCatalog.LoadBuiltIn();

            DbSettings settings = DbSettings.Load();
            await Db.MySql.InitAsync(settings);
            if (!Db.MySql.Available)
            {
                // MySQL 이 없으면 판 번호를 1 부터 다시 세게 되는데, 그러면 MongoDB 에 남은 예전 판 로그(_id = 판 번호)를
                // 덮어씁니다. 현재 시각(ms)에서 시작해 실행마다 겹치지 않게 합니다.
                Ids.Seed(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }
            await Db.Redis.InitAsync(settings.Redis);
            await Db.Mongo.InitAsync(settings.Mongo);
            if (Db.MySql.Available && Db.Redis.Available)
                await Db.Redis.RebuildAsync(StageCatalog.All.Select(s => s.Id), await Db.MySql.AllClearsAsync());
            SaveQueue.Start();

            Loop.Start();
            _ = Udp.StartAsync();

            _listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _listenSocket.Bind(new IPEndPoint(IPAddress.Any, StudentConfig.TcpPort));
            _listenSocket.Listen(512);

            Log.Good($"[TCP] 포트 {StudentConfig.TcpPort} 에서 접속을 기다립니다");
            Log.Info("Ctrl+C 로 끄면 남은 저장 작업을 마치고 종료합니다");

            _ = StatsLoopAsync();

            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                _shutdown.Cancel();
                try { _listenSocket.Close(); } catch { }
            };

            while (!_shutdown.IsCancellationRequested)
            {
                Socket clientSocket;
                try { clientSocket = await _listenSocket.AcceptAsync(_shutdown.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException)     { break; }

                clientSocket.NoDelay = true;

                var session = new ClientSession(clientSocket);
                _connections.TryAdd(session.ConnId, session);
                Log.Info($"[접속] {session.Tag} {session.RemoteIp}");

                _ = session.RunAsync();
            }

            await ShutdownAsync();
        }

        /// <summary>Ctrl+C : 접속 중인 사람을 종료 처리하고 저장 큐를 비운 뒤 끝냅니다.</summary>
        private async Task ShutdownAsync()
        {
            Log.Warn("[종료] 서버를 끕니다. 남은 저장 작업을 마칩니다...");
            foreach (ClientSession s in _connections.Values) s.Disconnect();
            await Task.Delay(200);   // 게임 루프가 이탈 처리를 큐에 넣을 시간
            await SaveQueue.FlushAsync(TimeSpan.FromSeconds(5));
            Log.Good($"[종료] 저장 완료 {SaveQueue.Saved}건, 실패 {SaveQueue.Failed}건, 남음 {SaveQueue.Pending}건");
        }

        // ═══════════════════════════════════════
        // 세션 관리
        // ═══════════════════════════════════════
        public void RegisterPlayer(ClientSession session) => _players[session.PlayerId] = session;

        public ClientSession? FindPlayer(int playerId)
        {
            _players.TryGetValue(playerId, out ClientSession? s);
            return s;
        }

        public void OnDisconnected(ClientSession session)
        {
            _connections.TryRemove(session.ConnId, out _);

            if (session.IsLoggedIn)
            {
                _players.TryRemove(session.PlayerId, out _);
                NicknameRegistry.Release(session.Nickname, session);
                SaveQueue.Enqueue(new PlayerLeftJob(session.PlayerId, DateTime.Now));

                // 방·게임 상태는 게임 루프만 바꿉니다. 나간 처리를 루프에 맡깁니다.
                Loop.Post(() => RoomManager.Leave(session, disconnected: true));
            }

            Log.Info($"[종료] {session.Tag}");
        }

        // ═══════════════════════════════════════
        // 5초마다 상태 출력
        // ═══════════════════════════════════════
        private async Task StatsLoopAsync()
        {
            while (true)
            {
                await Task.Delay(5000);

                Log.Info(
                    $"[통계 {StudentConfig.STUDENT_ID}] t={_uptime.Elapsed.TotalSeconds,5:F0}s | " +
                    $"접속 {_connections.Count,3} | 닉네임 {_players.Count,3} | 방 {RoomManager.RoomCount,3} | " +
                    $"틱 {Loop.TicksPerSecond,4:F1}/s | UDP 방향입력 {Udp.AppliedCount} 중복버림 {Udp.DroppedCount} " +
                    $"거부(남의키·연타) {Udp.RejectedCount} 사칭 {Udp.SpoofedCount} | " +
                    $"저장 큐 대기 {SaveQueue.Pending} 완료 {SaveQueue.Saved} 실패 {SaveQueue.Failed}");
            }
        }
    }
}
