using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 3] 클라이언트 예측 + 서버 재조정 (내 캐릭터)
    ///
    ///  서버 답(STATE)을 기다렸다 움직이면 왕복 지연만큼 키 반응이 늦습니다.
    ///  그래서 키를 누르면
    ///    1. MOVE 를 보내면서 그 입력(seq, 방향)을 "아직 확인 안 된 입력" 목록에 넣고
    ///    2. 서버와 같은 규칙(MazeRules.TryStep)으로 화면의 내 위치를 바로 옮깁니다.
    ///  STATE 가 오면
    ///    3. 서버가 처리했다고 알려 준 seq(ack) 이하는 목록에서 지우고
    ///    4. 서버 위치에서 시작해 남은 입력을 다시 적용한 곳을 새 예측 위치로 삼습니다.
    ///  규칙이 같으니 평소에는 예측이 맞고, 서버가 입력을 거부했다면(속도 제한, 재시작 대기 등)
    ///  4번에서 자연스럽게 서버 위치로 되돌아갑니다 (= 보정).
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class Predictor
    {
        private readonly List<(int Seq, string Dir)> _pending = new();
        private MazeGrid _grid = null!;

        /// <summary>화면에 그리는 내 위치 (예측)</summary>
        public int X { get; private set; }
        public int Y { get; private set; }

        /// <summary>마지막으로 받은 서버 위치</summary>
        public int ServerX { get; private set; }
        public int ServerY { get; private set; }

        /// <summary>예측이 틀려서 서버 위치로 고친 횟수</summary>
        public int Corrections { get; private set; }

        /// <summary>보냈지만 서버가 아직 처리했다고 알려 주지 않은 입력 수</summary>
        public int PendingCount => _pending.Count;

        public void Reset(MazeGrid grid, int x, int y)
        {
            _grid = grid;
            X = ServerX = x;
            Y = ServerY = y;
            _pending.Clear();
        }

        /// <summary>1~2. 입력을 기억하고 바로 움직입니다.</summary>
        public void ApplyLocal(int seq, string dir)
        {
            _pending.Add((seq, dir));
            (int x, int y) = (X, Y);
            Step(ref x, ref y, dir);
            X = x; Y = y;
        }

        /// <summary>3~4. 서버 위치와 ack 로 예측을 다시 맞춥니다. 위치가 바뀌었으면 true.</summary>
        public bool Reconcile(int serverX, int serverY, int ack)
        {
            ServerX = serverX;
            ServerY = serverY;

            _pending.RemoveAll(p => p.Seq <= ack);

            int x = serverX, y = serverY;
            foreach (var (_, dir) in _pending) Step(ref x, ref y, dir);

            bool corrected = x != X || y != Y;
            if (corrected) Corrections++;
            X = x; Y = y;
            return corrected;
        }

        /// <summary>서버와 같은 규칙. 종점이나 장애물 칸에 들어가면 서버처럼 더 움직이지 않습니다.</summary>
        private void Step(ref int x, ref int y, string dir)
        {
            char here = _grid[x, y];
            if (here == Tile.Goal || here == Tile.Obstacle) return;

            if (MazeRules.TryStep(_grid, x, y, dir, out int nx, out int ny))
            {
                x = nx;
                y = ny;
            }
        }
    }
}
