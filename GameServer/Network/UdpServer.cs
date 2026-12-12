using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>
    /// UDP 서버 — 소켓 하나를 모든 플레이어가 같이 씁니다.
    ///
    ///  받기 : HELLO|playerId|udpToken   UDP 주소 등록
    /// </summary>
    public class UdpServer
    {
        private Socket _socket = null!;

        public async Task StartAsync()
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(IPAddress.Any, StudentConfig.UdpPort));

            // Windows 에서 클라이언트가 꺼지면 ICMP 가 돌아와
            // 다음 ReceiveFrom 이 10054(ConnectionReset)로 터지는 것을 막습니다.
            try { _socket.IOControl((IOControlCode)(-1744830452), new byte[] { 0, 0, 0, 0 }, null); }
            catch { }

            Log.Good($"[UDP] 포트 {StudentConfig.UdpPort} 에서 이동 입력을 기다립니다");

            await ReceiveLoopAsync();
        }

        public void SendTo(byte[] data, EndPoint to)
        {
            try { _socket.SendTo(data, SocketFlags.None, to); }
            catch { /* 상대가 사라졌으면 그냥 버립니다 */ }
        }

        private async Task ReceiveLoopAsync()
        {
            byte[] buffer = new byte[512];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);

            while (true)
            {
                try
                {
                    var result = await _socket.ReceiveFromAsync(new ArraySegment<byte>(buffer), SocketFlags.None, any);

                    // 버퍼를 재사용하므로 받은 길이만큼만 문자열로 바꿉니다
                    string msg = Encoding.UTF8.GetString(buffer, 0, result.ReceivedBytes);
                    Handle(msg, result.RemoteEndPoint);
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 클라이언트 하나가 꺼진 것뿐입니다
                }
                catch (Exception ex)
                {
                    Log.Error($"[UDP] 수신 오류 : {ex.Message}");
                    await Task.Delay(50);
                }
            }
        }

        private void Handle(string msg, EndPoint from)
        {
            string[] parts = msg.Split('|');
            if (parts.Length < 2) return;
            if (!int.TryParse(parts[1], out int playerId)) return;

            ClientSession? session = GameServer.Instance.FindPlayer(playerId);
            if (session == null) return;

            switch (parts[0])
            {
                case UdpTag.HELLO:
                    HandleHello(session, parts, from);
                    break;
            }
        }

        /// <summary>
        /// HELLO|playerId|udpToken
        ///
        /// 토큰은 NICKNAME_OK 로 본인에게만 TCP 로 알려준 값입니다.
        /// 남의 playerId 를 적어 보내도 토큰을 모르면 주소를 등록할 수 없습니다.
        /// </summary>
        private void HandleHello(ClientSession session, string[] parts, EndPoint from)
        {
            if (parts.Length < 3 || parts[2] != session.UdpToken)
            {
                Log.Warn($"[UDP] {from} 에서 {session.Tag} 의 HELLO 토큰이 틀렸습니다 (사칭 의심)");
                return;
            }

            if (!from.Equals(session.UdpEndPoint))
            {
                session.UdpEndPoint = from;
                Log.Info($"[UDP] {session.Tag} 주소 등록 {from}");
            }

            SendTo(Encoding.UTF8.GetBytes($"{UdpTag.HELLO_OK}|{session.PlayerId}"), from);
        }
    }
}
