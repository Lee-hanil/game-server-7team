using System;
using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 3] 클라이언트 예측 + 서버 재조정
    ///
    ///  캐릭터의 진짜 위치는 서버만 정합니다. 그런데 서버 답(STATE)을 기다렸다가 그리면
    ///  내가 방향을 바꾼 것이 왕복 지연만큼 늦게 보이고, 캐릭터가 계속 달리는 게임이라 늦은 만큼 벽에 가까워 보입니다.
    ///
    ///  그래서 클라이언트도 서버와 같은 규칙(MazeRules)으로 "지금" 캐릭터가 어디 있을지 계산합니다.
    ///   1. 마지막으로 받은 서버 상태(위치·방향·다음 한 칸 틱)에서 출발해
    ///   2. 아직 서버가 처리했다고 알려 주지 않은(ack 전) 내 입력을 보낸 시각에 적용하고
    ///   3. 추정한 현재 서버 틱까지 한 칸씩 나아가 봅니다.
    ///  새 STATE 가 오면, 예전 예측이 그 틱에 있다고 본 칸과 서버 칸이 다르면 "보정" 으로 셉니다
    ///  (상대가 방향을 바꿨거나, 내 입력이 늦게 도착해 한 칸 더 갔거나, 서버가 내 입력을 거부한 경우).
    ///  그다음 ack 까지 처리된 입력은 지우고, 새 서버 상태에서 다시 계산합니다 (재조정).
    ///
    ///  예측은 부딪힘·코인·클리어를 정하지 않습니다. 벽이나 장애물 앞에서는 멈춘 채 서버 판정을 기다립니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class Predictor
    {
        private MazeGrid _grid = null!;

        // ── 마지막으로 받은 서버 상태 ──
        private bool   _has;
        private long   _sTick;
        private int    _sx, _sy;
        private string _sDir = MazeRules.NO_DIR;
        private bool   _sMoving;
        private long   _sNext;
        private int    _stepTicks = 6;

        /// <summary>서버가 아직 처리했다고 알려 주지 않은 내 입력 (seq 순서)</summary>
        private readonly List<(int Seq, string Dir, double SentTick)> _pending = new();

        public int    ServerX      => _sx;
        public int    ServerY      => _sy;
        public string ServerDir    => _sDir;
        public bool   ServerMoving => _sMoving;
        public int    PendingCount => _pending.Count;
        public int    Corrections { get; private set; }

        /// <summary>판 시작·재시작 때. 확인 안 된 입력도 버립니다.</summary>
        public void Reset(MazeGrid grid, int x, int y, int stepTicks)
        {
            _grid = grid;
            _pending.Clear();
            _has = false;
            _sx = x; _sy = y;
            _sDir = MazeRules.NO_DIR;
            _sMoving = false;
            _stepTicks = Math.Max(1, stepTicks);
        }

        public void ResetCorrections() => Corrections = 0;

        /// <summary>방향 키를 보낸 순간 부릅니다 (서버 답을 기다리지 않음)</summary>
        public void AddLocal(int seq, string dir, double nowTick) => _pending.Add((seq, dir, nowTick));

        /// <summary>새 서버 상태. 예측이 틀렸으면 true (보정).</summary>
        public bool OnServerState(long tick, int x, int y, string dir, bool moving, long nextStepTick, int stepTicks, int myAck)
        {
            bool corrected = false;
            if (_has && tick > _sTick)
            {
                var p = Simulate(tick);
                if (p.X != x || p.Y != y) { Corrections++; corrected = true; }
            }

            _has = true;
            _sTick = tick; _sx = x; _sy = y; _sDir = dir; _sMoving = moving; _sNext = nextStepTick;
            _stepTicks = Math.Max(1, stepTicks);
            _pending.RemoveAll(i => i.Seq <= myAck);
            return corrected;
        }

        /// <summary>지금(추정 서버 틱) 캐릭터를 그릴 위치. 다음 칸으로 가는 중이면 소수 좌표입니다.</summary>
        public (double X, double Y, string Dir, bool Moving) Predict(double nowTick)
        {
            var s = Simulate(nowTick);
            if (!s.Moving || s.Blocked || !MazeRules.TryParseDir(s.Dir, out int dx, out int dy))
                return (s.X, s.Y, s.Dir, s.Moving);

            // 다음 칸이 막혀 있으면(벽·장애물) 미끄러지지 않고 칸에 둡니다. 부딪힐지는 서버가 정합니다.
            if (!MazeRules.TryStep(_grid, s.X, s.Y, s.Dir, out int nx, out int ny) || _grid[nx, ny] == Tile.Obstacle)
                return (s.X, s.Y, s.Dir, s.Moving);

            double progress = Math.Clamp(1.0 - (s.Next - nowTick) / _stepTicks, 0, 1);
            return (s.X + dx * progress, s.Y + dy * progress, s.Dir, s.Moving);
        }

        /// <summary>서버 상태에서 출발해 targetTick 까지 서버와 같은 순서로 진행해 봅니다.</summary>
        private (int X, int Y, string Dir, bool Moving, long Next, bool Blocked) Simulate(double targetTick)
        {
            int x = _sx, y = _sy;
            string dir = _sDir;
            bool moving = _sMoving, blocked = false;
            long next = _sNext;
            int i = 0;

            while (true)
            {
                // 서버도 같은 틱이면 입력을 먼저 적용하고 한 칸 나아갑니다
                double evt  = i < _pending.Count ? Math.Max(_pending[i].SentTick, _sTick) : double.MaxValue;
                double step = moving && !blocked ? next : double.MaxValue;
                if (Math.Min(evt, step) > targetTick) break;

                if (evt <= step)
                {
                    dir = _pending[i].Dir;
                    if (!moving) { moving = true; next = (long)Math.Ceiling(evt); }
                    i++;
                }
                else
                {
                    if (MazeRules.TryStep(_grid, x, y, dir, out int nx, out int ny) && _grid[nx, ny] != Tile.Obstacle)
                    {
                        x = nx; y = ny;
                        if (_grid[nx, ny] == Tile.Goal) blocked = true;   // 종점 — 서버가 클리어를 알려 줄 것
                    }
                    else blocked = true;   // 부딪힐 자리 — 서버 판정을 기다립니다
                    next += _stepTicks;
                }
            }
            return (x, y, dir, moving, next, blocked);
        }
    }
}
