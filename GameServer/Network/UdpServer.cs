using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MazeEscape
{
    /// <summary>
    /// UDP 서버 — 소켓 하나를 모든 플레이어가 같이 씁니다.
    ///
    ///  받기 : HELLO|playerId|udpToken   UDP 주소 등록
    ///         MOVE|playerId|seq|dir       이동 입력 (방향만. 위치는 서버가 계산)
    ///  보내기 : STATE|tick|id,x,y,ack|...  틱마다 Room 이 보냄
    /// </summary>
    public class UdpServer
    {
        private Socket _socket = null!;

        private int _applied, _dropped, _speedLimited, _spoofed;

        /// <summary>실제로 한 칸 움직인 입력 수</summary>
        public int AppliedCount      => Volatile.Read(ref _applied);
        /// <summary>중복·역순이라 버린 입력 수</summary>
        public int DroppedCount      => Volatile.Read(ref _dropped);
        /// <summary>속도 제한으로 거부한 입력 수 (치팅 방어)</summary>
        public int SpeedLimitedCount => Volatile.Read(ref _speedLimited);
        /// <summary>등록되지 않은 주소에서 온 입력 수 (사칭)</summary>
        public int SpoofedCount      => Volatile.Read(ref _spoofed);

        public void CountApplied()      => Interlocked.Increment(ref _applied);
        public void CountDropped()      => Interlocked.Increment(ref _dropped);
        public void CountSpeedLimited() => Interlocked.Increment(ref _speedLimited);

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

                case UdpTag.MOVE:
                    HandleMove(session, parts, from);
                    break;
            }
        }

        /// <summary>
        /// MOVE|playerId|seq|dir
        ///
        /// 여기서는 형식과 보낸 주소만 확인하고, 판정은 게임 루프에 맡깁니다.
        /// </summary>
        private void HandleMove(ClientSession session, string[] parts, EndPoint from)
        {
            if (parts.Length < 4) return;
            if (!int.TryParse(parts[2], out int seq)) return;
            string dir = parts[3];
            if (!MazeRules.TryParseDir(dir, out _, out _)) return;

            // 패킷 안의 playerId 는 누구나 적을 수 있습니다.
            // HELLO 로 등록된 주소가 아닌 곳에서 온 입력은 남의 캐릭터를 움직이려는 것이므로 버립니다.
            if (!from.Equals(session.UdpEndPoint))
            {
                Interlocked.Increment(ref _spoofed);
                return;
            }

            GameServer.Instance.Loop.Post(() => RoomManager.OnMove(session, seq, dir));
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
