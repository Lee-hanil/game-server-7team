using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>
    /// 클라이언트 한 명과의 TCP 연결
    ///
    /// 받기 : RunAsync 루프가 ReceiveAsync 로 패킷을 하나씩 꺼내 PacketRouter 로 넘깁니다.
    /// 보내기 : Send() 는 보낼 바이트를 큐(Channel)에 넣기만 하고, SendLoopAsync 하나가 순서대로 보냅니다.
    ///          게임 루프 스레드와 수신 스레드가 동시에 보내도 바이트가 섞이지 않고 순서도 지켜집니다.
    /// </summary>
    public class ClientSession
    {
        private static int _nextConnId;

        public int    ConnId   { get; }
        public int    PlayerId { get; private set; }
        public string Nickname { get; private set; } = "";
        public string UdpToken { get; private set; } = "";
        public string RemoteIp { get; }

        /// <summary>NICKNAME_OK 를 받은 뒤에 true. 그 전에는 닉네임 요청 말고는 받지 않습니다.</summary>
        public bool IsLoggedIn  => PlayerId != 0;
        public bool IsConnected => Volatile.Read(ref _connected) == 1;

        public string Tag => IsLoggedIn ? $"{Nickname}(#{PlayerId})" : $"접속{ConnId}";

        private EndPoint? _udpEndPoint;

        /// <summary>HELLO 로 등록된 UDP 주소. 이 주소에서 온 MOVE 만 받습니다.</summary>
        public EndPoint? UdpEndPoint
        {
            get => Volatile.Read(ref _udpEndPoint);
            set => Volatile.Write(ref _udpEndPoint, value);
        }

        /// <summary>들어가 있는 방. 게임 루프 스레드에서만 읽고 씁니다.</summary>
        public Room? Room { get; set; }

        private readonly Socket _socket;
        private readonly Channel<byte[]> _sendQueue =
            Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        private int _connected = 1;

        public ClientSession(Socket socket)
        {
            _socket  = socket;
            ConnId   = Interlocked.Increment(ref _nextConnId);
            RemoteIp = (socket.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        }

        public void Login(int playerId, string nickname, string udpToken)
        {
            Nickname = nickname;
            UdpToken = udpToken;
            PlayerId = playerId;
        }

        // ═══════════════════════════════════════
        // 수신 루프
        // ═══════════════════════════════════════
        public async Task RunAsync()
        {
            _ = SendLoopAsync();

            try
            {
                while (IsConnected)
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;

                    // 형식이 깨진 패킷 하나 때문에 연결이나 서버가 죽으면 안 됩니다.
                    // 그 패킷만 버리고 다음 패킷을 계속 받습니다.
                    try
                    {
                        await PacketRouter.HandleAsync(this, json);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"{Tag} 잘못된 패킷을 버립니다 : {ex.GetType().Name} {ex.Message}");
                    }
                }
            }
            catch (SocketException)       { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.Error($"{Tag} 수신 중 오류 : {ex.Message}");
            }
            finally
            {
                Disconnect();
            }
        }

        // ═══════════════════════════════════════
        // 전송
        // ═══════════════════════════════════════
        public void Send(object packet)
        {
            if (!IsConnected) return;
            _sendQueue.Writer.TryWrite(PacketHelper.Frame(packet));
        }

        private async Task SendLoopAsync()
        {
            try
            {
                await foreach (byte[] frame in _sendQueue.Reader.ReadAllAsync())
                    await PacketHelper.SendFrameAsync(_socket, frame);
            }
            catch
            {
                Disconnect();
            }
        }

        // ═══════════════════════════════════════
        // 종료 — 몇 번 불려도 한 번만 처리합니다
        // ═══════════════════════════════════════
        public void Disconnect()
        {
            if (Interlocked.Exchange(ref _connected, 0) == 0) return;

            _sendQueue.Writer.TryComplete();
            try { _socket.Shutdown(SocketShutdown.Both); } catch { }
            try { _socket.Close(); } catch { }

            GameServer.Instance.OnDisconnected(this);
        }
    }
}
