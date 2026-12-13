using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MazeEscape
{
    /// <summary>
    /// TCP 패킷을 종류별 처리로 나눠 줍니다.
    ///
    /// async Task 로 만들어서 ClientSession 이 await 합니다.
    /// 처리 중 예외가 나면 RunAsync 의 try/catch 로 돌아가 그 패킷만 버려집니다.
    /// (async void 였다면 예외가 스레드풀에서 터져 서버 프로세스가 죽습니다)
    /// </summary>
    public static class PacketRouter
    {
        public static async Task HandleAsync(ClientSession session, string json)
        {
            JObject obj = JObject.Parse(json);

            JToken? typeToken = obj["Type"];
            if (typeToken == null || typeToken.Type != JTokenType.Integer)
            {
                Log.Warn($"{session.Tag} Type 필드가 없는 패킷을 버립니다");
                return;
            }

            int type = typeToken.Value<int>();

            // 닉네임을 정하기 전에는 닉네임 요청만 받습니다.
            if (!session.IsLoggedIn && type != PacketType.NICKNAME_REQ)
            {
                session.Send(new ErrorPacket { Message = "닉네임을 먼저 정하세요" });
                return;
            }

            GameLoop loop = GameServer.Instance.Loop;

            switch (type)
            {
                case PacketType.NICKNAME_REQ:
                    await Lobby.HandleNicknameAsync(session, obj.ToObject<NicknameReq>()!);
                    break;

                case PacketType.ROOM_CREATE:
                {
                    RoomCreate req = obj.ToObject<RoomCreate>()!;
                    loop.Post(() => RoomManager.Create(session, req.StageId, req.Practice));
                    break;
                }

                case PacketType.ROOM_JOIN:
                {
                    string code = obj.ToObject<RoomJoin>()!.RoomCode ?? "";
                    loop.Post(() => RoomManager.Join(session, code));
                    break;
                }

                case PacketType.ROOM_LEAVE:
                    loop.Post(() => RoomManager.Leave(session, disconnected: false));
                    break;

                case PacketType.RANKING_REQ:
                    await Lobby.HandleRankingAsync(session, obj.ToObject<RankingReq>()!.StageId);
                    break;

                default:
                    Log.Warn($"{session.Tag} 모르는 패킷 타입 {type}");
                    break;
            }
        }
    }
}
