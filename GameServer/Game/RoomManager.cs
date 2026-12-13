using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace MazeEscape
{
    /// <summary>
    /// 방 목록 (메모리). 게임 루프 스레드에서만 부릅니다.
    /// </summary>
    public static class RoomManager
    {
        /// <summary>헷갈리는 0·O·1·I 를 뺀 영문·숫자</summary>
        private const string CODE_CHARS = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        private const int CODE_LEN = 6;

        private static readonly Dictionary<string, Room> _rooms = new();
        private static readonly Random _rng = new();
        private static int _roomCount;

        /// <summary>통계 출력용 (다른 스레드에서 읽음)</summary>
        public static int RoomCount => Volatile.Read(ref _roomCount);

        // ═══════════════════════════════════════
        // 방 만들기
        // ═══════════════════════════════════════
        public static void Create(ClientSession s, int stageId, bool practice = false)
        {
            if (!s.IsConnected) return;

            if (s.Room != null)
            {
                s.Send(new ErrorPacket { Message = "이미 방에 들어가 있습니다" });
                return;
            }

            Stage? stage = StageCatalog.Find(stageId);
            if (stage == null)
            {
                s.Send(new ErrorPacket { Message = $"없는 스테이지입니다 ({stageId})" });
                return;
            }

            // 활성 방과 겹치면 다시 뽑습니다
            string code;
            do { code = NewCode(); } while (_rooms.ContainsKey(code));

            var room = new Room(code, stage, s, practice);
            _rooms[code] = room;
            s.Room = room;
            UpdateCount();

            // 혼자 연습 : 상대를 기다리지 않고 바로 시작합니다 (게임 중이라 다른 사람은 이 코드로 못 들어옴)
            if (practice)
            {
                Log.Info($"[방] {code} 혼자 연습 - {s.Tag}, 스테이지 {stage.Id} {stage.Name}");
                room.StartGame(GameServer.Instance.Loop.NowMs);
                return;
            }

            s.Send(new RoomCreated { RoomCode = code, StageId = stage.Id, StageName = stage.Name });
            Log.Info($"[방] {code} 생성 - 방장 {s.Tag}, 스테이지 {stage.Id} {stage.Name}");
        }

        // ═══════════════════════════════════════
        // 코드로 입장
        // ═══════════════════════════════════════
        public static void Join(ClientSession s, string rawCode)
        {
            if (!s.IsConnected) return;

            if (s.Room != null)
            {
                s.Send(new ErrorPacket { Message = "이미 방에 들어가 있습니다" });
                return;
            }

            string code = rawCode.Trim().ToUpperInvariant();

            if (!_rooms.TryGetValue(code, out Room? room))
            {
                s.Send(new RoomJoinFail { Reason = FailReason.NOT_FOUND });
                return;
            }
            if (room.State != RoomState.Waiting)
            {
                s.Send(new RoomJoinFail { Reason = FailReason.PLAYING });
                return;
            }
            if (room.Members.Count >= Room.CAPACITY)
            {
                s.Send(new RoomJoinFail { Reason = FailReason.FULL });
                return;
            }

            room.Members.Add(s);
            s.Room = room;

            var joined = new RoomJoined
            {
                RoomCode  = room.Code,
                StageId   = room.Stage.Id,
                StageName = room.Stage.Name,
                Nicknames = room.Members.Select(m => m.Nickname).ToList(),
            };
            foreach (ClientSession m in room.Members) m.Send(joined);

            Log.Info($"[방] {code} 입장 - {s.Tag} ({room.Members.Count}/{Room.CAPACITY})");

            // 두 명이 모이면 바로 시작합니다
            if (room.Members.Count == Room.CAPACITY)
                room.StartGame(GameServer.Instance.Loop.NowMs);
        }

        // ═══════════════════════════════════════
        // 나가기 (ROOM_LEAVE 또는 연결 끊김)
        // ═══════════════════════════════════════
        public static void Leave(ClientSession s, bool disconnected)
        {
            Room? room = s.Room;
            if (room == null) return;

            // 게임 중에 나가면 판을 중간 이탈로 끝내고 남은 사람에게 알립니다
            if (room.State == RoomState.Playing)
            {
                room.Abandon(s, GameServer.Instance.Loop.NowMs);
                foreach (ClientSession m in room.Members) m.Room = null;
                Remove(room);
                return;
            }

            room.Members.Remove(s);
            s.Room = null;

            // 대기실에서 나가면 방을 지웁니다 (방장 혼자 있는 방)
            if (room.Members.Count == 0) Remove(room);

            Log.Info($"[방] {room.Code} 퇴장 - {s.Tag}{(disconnected ? " (연결 끊김)" : "")}");
        }

        // ═══════════════════════════════════════
        // 틱
        // ═══════════════════════════════════════
        public static void Tick(long nowMs, long tick)
        {
            List<Room>? ended = null;

            foreach (Room room in _rooms.Values)
            {
                room.Tick(nowMs, tick);
                if (room.State == RoomState.Ended) (ended ??= new()).Add(room);
            }

            // 클리어로 끝난 방은 지우고 두 명을 로비로 돌려보냅니다
            if (ended != null)
                foreach (Room room in ended)
                {
                    foreach (ClientSession m in room.Members) m.Room = null;
                    Remove(room);
                }
        }

        /// <summary>UDP 로 받은 이동 입력을 그 사람의 방에 넣습니다 (게임 루프에서 실행).</summary>
        public static void OnMove(ClientSession s, int seq, string dir)
        {
            s.Room?.EnqueueMove(s, seq, dir);
        }

        private static void Remove(Room room)
        {
            _rooms.Remove(room.Code);
            UpdateCount();
        }

        private static void UpdateCount() => Volatile.Write(ref _roomCount, _rooms.Count);

        private static string NewCode()
        {
            var buf = new char[CODE_LEN];
            for (int i = 0; i < CODE_LEN; i++) buf[i] = CODE_CHARS[_rng.Next(CODE_CHARS.Length)];
            return new string(buf);
        }
    }
}
