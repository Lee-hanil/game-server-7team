using System.Collections.Generic;

namespace MazeEscape
{
    public enum RoomState { Waiting, Playing, Ended }

    /// <summary>방 하나. 게임 루프 스레드에서만 읽고 씁니다.</summary>
    public class Room
    {
        public const int CAPACITY = 2;

        public string Code  { get; }
        public Stage  Stage { get; }
        public ClientSession Host { get; }
        public RoomState State { get; set; } = RoomState.Waiting;

        public List<ClientSession> Members { get; } = new();

        public Room(string code, Stage stage, ClientSession host)
        {
            Code  = code;
            Stage = stage;
            Host  = host;
            Members.Add(host);
        }
    }
}
