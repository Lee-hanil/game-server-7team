using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 1] TCP 길이 머리말
    ///
    ///  패킷 형식 : [ 본문길이(4바이트) ][ JSON 본문 ]
    ///
    ///  TCP 는 바이트 흐름이라 "패킷 경계" 가 없습니다.
    ///  보낸 쪽이 Send 를 두 번 해도 받는 쪽은 한 번에 받거나, 반대로 쪼개서 받습니다.
    ///  그래서 본문 앞에 길이를 붙이고, 받는 쪽은 그 길이만큼 다 찰 때까지 반복해서 읽습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class PacketHelper
    {
        /// <summary>한 패킷의 본문 최대 크기 (이보다 크면 악성 패킷으로 보고 끊습니다)</summary>
        public const int MAX_BODY = 16 * 1024;

        /// <summary>패킷 객체를 [길이 4바이트][JSON] 바이트 배열로 만듭니다.</summary>
        public static byte[] Frame(object packet)
        {
            string json = JsonConvert.SerializeObject(packet);
            byte[] body = Encoding.UTF8.GetBytes(json);

            byte[] full = new byte[4 + body.Length];
            BitConverter.GetBytes(body.Length).CopyTo(full, 0);
            body.CopyTo(full, 4);
            return full;
        }

        /// <summary>만들어 둔 바이트를 끝까지 보냅니다. SendAsync 도 일부만 보낼 수 있어서 반복합니다.</summary>
        public static async Task SendFrameAsync(Socket socket, byte[] full)
        {
            int sent = 0;
            while (sent < full.Length)
            {
                sent += await socket.SendAsync(
                    new ArraySegment<byte>(full, sent, full.Length - sent),
                    SocketFlags.None);
            }
        }

        /// <summary>
        /// 패킷 하나를 받습니다. 상대가 연결을 닫았거나 길이가 이상하면 null.
        ///
        /// 블로킹 Receive 를 Task.Run 으로 감싸지 않고 진짜 비동기 ReceiveAsync 를 씁니다.
        /// 기다리는 동안 스레드를 붙잡지 않으므로 접속자가 늘어도 스레드가 늘지 않습니다.
        /// </summary>
        public static async Task<string?> ReceiveAsync(Socket socket)
        {
            byte[] header = new byte[4];
            if (!await ReadExactAsync(socket, header, 4)) return null;

            int bodyLength = BitConverter.ToInt32(header, 0);
            if (bodyLength <= 0 || bodyLength > MAX_BODY) return null;

            byte[] body = new byte[bodyLength];
            if (!await ReadExactAsync(socket, body, bodyLength)) return null;

            return Encoding.UTF8.GetString(body, 0, bodyLength);
        }

        /// <summary>size 바이트를 다 받을 때까지 반복해서 읽습니다. 연결이 끊기면 false.</summary>
        private static async Task<bool> ReadExactAsync(Socket socket, byte[] buffer, int size)
        {
            int read = 0;
            while (read < size)
            {
                int n = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer, read, size - read), SocketFlags.None);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }
    }
}
