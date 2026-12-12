using System;
using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>
    /// [배운 내용 2] 상대 위치 보간 (스냅샷 보간)
    ///
    /// 서버는 매 틱(33ms) UDP STATE 로 모두의 칸 좌표를 보냅니다. 상대는 100ms 에 한 칸씩 움직이므로
    /// 받은 좌표를 그대로 그리면 칸에서 칸으로 '툭툭' 순간이동하고, 패킷이 늦거나 몰려 오면 더 튑니다.
    ///
    /// 그래서 상대는 "지금"이 아니라 RENDER_DELAY_MS(100ms) 전의 서버 시각을 그립니다.
    /// 100ms 늦게 그리면 다음 칸으로 옮겨 간 스냅샷이 이미 손에 있으므로,
    /// 이전 칸 → 다음 칸 사이를 이동 시간(MOVE_INTERVAL_MS)에 걸쳐 선형 보간할 수 있습니다.
    ///  - 서버 시각은 "받은 틱 번호 × 틱 길이 - 받은 로컬 시각" 차이를 부드럽게 평균 내서 추정합니다.
    ///  - 두 칸 이상 떨어진 변화(재시작 순간이동)는 보간하지 않고 바로 옮깁니다.
    ///  - 내 캐릭터는 보간하지 않고 클라 예측(Prediction.cs)으로 바로 움직입니다.
    /// </summary>
    public sealed class Interpolator
    {
        public const int RENDER_DELAY_MS = 100;

        /// <summary>위치가 바뀐 스냅샷만 모아 둡니다 (틱 오름차순)</summary>
        private readonly List<(long Tick, int X, int Y)> _changes = new();
        /// <summary>_changes 첫 항목 직전의 위치 (= 이미 지나간 마지막 위치)</summary>
        private int _baseX, _baseY;
        /// <summary>가장 최근에 받은 위치 (변화 감지용)</summary>
        private int _lastX, _lastY;

        private double _tickMs = MazeRules.TICK_MS;
        private bool   _clockReady;
        /// <summary>서버 시각(ms) - 로컬 시각(ms) 추정값</summary>
        private double _clockOffsetMs;

        /// <summary>지금 그리고 있는 서버 틱 (화면 표시용)</summary>
        public double RenderTick { get; private set; }
        /// <summary>마지막으로 받은 서버 틱</summary>
        public long LatestTick { get; private set; } = -1;
        public int  BufferedMoves => _changes.Count;
        public int  Teleports { get; private set; }

        public void Reset(int x, int y, double tickMs, bool resetClock)
        {
            _changes.Clear();
            _baseX = _lastX = x;
            _baseY = _lastY = y;
            _tickMs = tickMs > 0 ? tickMs : MazeRules.TICK_MS;
            if (resetClock) { _clockReady = false; LatestTick = -1; }
        }

        /// <summary>STATE 에서 상대 좌표를 받을 때 부릅니다. 오래된 틱은 호출 전에 걸러져 있습니다.</summary>
        public void Add(long tick, int x, int y, long nowMs)
        {
            // 서버 시각 추정: 패킷마다 흔들리므로 10% 씩만 따라갑니다. 크게 어긋나면(재접속 등) 바로 맞춥니다.
            double target = tick * _tickMs - nowMs;
            if (!_clockReady || Math.Abs(target - _clockOffsetMs) > 500)
            {
                _clockOffsetMs = target;
                _clockReady = true;
            }
            else _clockOffsetMs += (target - _clockOffsetMs) * 0.1;

            LatestTick = tick;

            if (x == _lastX && y == _lastY) return;
            _lastX = x; _lastY = y;
            _changes.Add((tick, x, y));

            // 화면이 한동안 안 그려졌어도 목록이 끝없이 늘지 않게 합니다
            while (_changes.Count > 64) Fold();
        }

        /// <summary>지금 화면에 그릴 상대 위치 (칸 단위, 소수)</summary>
        public (double X, double Y) Sample(long nowMs)
        {
            if (!_clockReady) return (_lastX, _lastY);

            double serverTick = (nowMs + _clockOffsetMs) / _tickMs;
            // 패킷이 끊기면 마지막 틱보다 너무 앞서 나가지 않게 합니다
            serverTick = Math.Min(serverTick, LatestTick + 2);
            double rt = serverTick - RENDER_DELAY_MS / _tickMs;
            RenderTick = rt;

            // 렌더 시각이 지나간 변화는 확정 위치로 접습니다
            while (_changes.Count > 0 && _changes[0].Tick <= rt) Fold();

            if (_changes.Count == 0) return (_baseX, _baseY);

            var next = _changes[0];
            int dist = Math.Abs(next.X - _baseX) + Math.Abs(next.Y - _baseY);
            if (dist != 1) return (_baseX, _baseY);   // 순간이동은 그 틱이 되면 바로 옮깁니다

            // 다음 칸에 도착한 틱까지 이동 시간(100ms ≈ 3틱)에 걸쳐 미끄러지듯 옮깁니다
            double moveTicks = MazeRules.MOVE_INTERVAL_MS / _tickMs;
            double start = next.Tick - moveTicks;
            if (rt <= start) return (_baseX, _baseY);

            double t = Math.Clamp((rt - start) / moveTicks, 0, 1);
            return (_baseX + (next.X - _baseX) * t, _baseY + (next.Y - _baseY) * t);
        }

        private void Fold()
        {
            var c = _changes[0];
            if (Math.Abs(c.X - _baseX) + Math.Abs(c.Y - _baseY) > 1) Teleports++;
            _baseX = c.X; _baseY = c.Y;
            _changes.RemoveAt(0);
        }
    }
}
