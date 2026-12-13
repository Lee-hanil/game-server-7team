using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    /// <summary>
    /// 서버와의 TCP·UDP 연결
    ///
    /// 받은 패킷은 바로 처리하지 않고 Inbox 큐에 넣기만 합니다.
    /// 화면을 그리는 메인 루프가 큐를 꺼내 처리하므로 상태를 한 스레드에서만 바꿉니다.
    /// </summary>
    public sealed class Connection
    {
        public ConcurrentQueue<JObject> TcpInbox { get; } = new();
        public ConcurrentQueue<string>  UdpInbox { get; } = new();

        public string Host { get; }
        public bool   TcpConnected => Volatile.Read(ref _tcpConnected) == 1;
        public bool   UdpReady     => Volatile.Read(ref _udpReady) == 1;
        public string UdpError     { get; private set; } = "";

        /// <summary>
        /// 시연용 인공 지연(ms, 왕복). 같은 PC 에서는 지연이 거의 0 이라 예측·보간의 효과가 안 보이므로
        /// UDP 를 보낼 때와 받을 때 각각 절반씩 늦춥니다. 인게임에서 L 키로 바꿉니다.
        /// </summary>
        public int LagMs { get; set; }

        private Socket? _tcp;
        private Socket? _udp;
        private IPEndPoint? _udpServer;
        /// <summary>서버 주소. "localhost" 같은 이름을 주면 IPv4 주소로 바꿔 둡니다.</summary>
        private IPAddress _serverAddr = IPAddress.Loopback;
        private readonly object _sendLock = new();
        private int _tcpConnected;
        private int _udpReady;

        public Connection(string host)
        {
            Host = host;
        }

        // ═══════════════════════════════════════
        // TCP
        // ═══════════════════════════════════════
        public async Task<bool> ConnectAsync()
        {
            try
            {
                if (!IPAddress.TryParse(Host, out IPAddress? addr))
                    addr = Array.Find(await Dns.GetHostAddressesAsync(Host), a => a.AddressFamily == AddressFamily.InterNetwork)
                           ?? throw new SocketException((int)SocketError.HostNotFound);
                _serverAddr = addr;

                _tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await _tcp.ConnectAsync(_serverAddr, StudentConfig.TcpPort);
                Volatile.Write(ref _tcpConnected, 1);
                _ = TcpReceiveLoopAsync(_tcp);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>[길이 4바이트][JSON] 으로 보냅니다. 메인 스레드에서만 부르지만 혹시 몰라 잠급니다.</summary>
        public void Send(object packet)
        {
            Socket? tcp = _tcp;
            if (tcp == null || !TcpConnected) return;

            byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(packet));
            byte[] full = new byte[4 + body.Length];
            BitConverter.GetBytes(body.Length).CopyTo(full, 0);
            body.CopyTo(full, 4);

            try
            {
                lock (_sendLock)
                {
                    int sent = 0;
                    while (sent < full.Length)
                        sent += tcp.Send(full, sent, full.Length - sent, SocketFlags.None);
                }
            }
            catch
            {
                Volatile.Write(ref _tcpConnected, 0);
            }
        }

        private async Task TcpReceiveLoopAsync(Socket tcp)
        {
            byte[] header = new byte[4];
            try
            {
                while (true)
                {
                    // 헤더 4바이트, 본문 길이만큼을 각각 끝까지 읽습니다 (TCP 는 쪼개져 올 수 있음)
                    if (!await ReadExactAsync(tcp, header, 4)) break;

                    int len = BitConverter.ToInt32(header, 0);
                    if (len <= 0 || len > 64 * 1024) break;

                    byte[] body = new byte[len];
                    if (!await ReadExactAsync(tcp, body, len)) break;

                    try
                    {
                        TcpInbox.Enqueue(JObject.Parse(Encoding.UTF8.GetString(body, 0, len)));
                    }
                    catch { /* 깨진 패킷 하나는 버립니다 */ }
                }
            }
            catch { }

            Volatile.Write(ref _tcpConnected, 0);
        }

        private static async Task<bool> ReadExactAsync(Socket socket, byte[] buffer, int size)
        {
            int read = 0;
            while (read < size)
            {
                int n = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, read, size - read), SocketFlags.None);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }

        // ═══════════════════════════════════════
        // UDP
        // ═══════════════════════════════════════

        /// <summary>
        /// UDP 를 시작하고, 서버가 HELLO_OK 로 답할 때까지 HELLO 를 반복해서 보냅니다
        /// (UDP 는 첫 패킷이 사라질 수 있으므로).
        /// </summary>
        public void StartUdp(int playerId, string token)
        {
            try
            {
                _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

                // 받기를 시작하려면 먼저 Bind 해야 합니다. 포트 0 = OS 가 빈 포트를 골라줍니다.
                _udp.Bind(new IPEndPoint(IPAddress.Any, 0));
                _udpServer = new IPEndPoint(_serverAddr, StudentConfig.UdpPort);

                _ = UdpReceiveLoopAsync(_udp, playerId);
                _ = HelloLoopAsync(playerId, token);
            }
            catch (Exception ex)
            {
                UdpError = "UDP 시작 실패 : " + ex.Message;
            }
        }

        private async Task HelloLoopAsync(int playerId, string token)
        {
            while (!UdpReady && TcpConnected)
            {
                SendUdp($"{UdpTag.HELLO}|{playerId}|{token}");
                await Task.Delay(500);
            }
        }

        public void SendUdp(string msg)
        {
            int lag = LagMs;
            if (lag > 0) { _ = Task.Delay(lag / 2).ContinueWith(_ => SendUdpNow(msg)); return; }
            SendUdpNow(msg);
        }

        private void SendUdpNow(string msg)
        {
            Socket? udp = _udp;
            if (udp == null || _udpServer == null) return;

            try
            {
                udp.SendTo(Encoding.UTF8.GetBytes(msg), SocketFlags.None, _udpServer);
            }
            catch (Exception ex)
            {
                UdpError = "UDP 전송 실패 : " + ex.Message;
            }
        }

        private async Task UdpReceiveLoopAsync(Socket udp, int playerId)
        {
            byte[] buffer = new byte[2048];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);

            while (true)
            {
                try
                {
                    var r = await udp.ReceiveFromAsync(new ArraySegment<byte>(buffer), SocketFlags.None, any);
                    string msg = Encoding.UTF8.GetString(buffer, 0, r.ReceivedBytes);

                    if (msg.StartsWith(UdpTag.HELLO_OK)) Volatile.Write(ref _udpReady, 1);
                    else if (LagMs > 0) _ = Task.Delay(LagMs / 2).ContinueWith(_ => UdpInbox.Enqueue(msg));
                    else UdpInbox.Enqueue(msg);
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 서버가 잠깐 없었던 것 (Windows ICMP) — 계속 받습니다
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    UdpError = $"UDP 수신 중단 : {ex.GetType().Name} {ex.Message}";
                    break;
                }
            }
        }

        public void Close()
        {
            try { _tcp?.Close(); } catch { }
            try { _udp?.Close(); } catch { }
            Volatile.Write(ref _tcpConnected, 0);
        }
    }
}
