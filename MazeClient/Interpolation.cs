using System;
using System.Collections.Generic;

namespace MazeEscape
{
    /// <summary>
    /// 서버 시각 추정. STATE 의 틱 번호와 받은 로컬 시각으로 "지금 서버는 몇 틱쯤인가" 를 계산합니다.
    /// 보간(100ms 전을 그림)과 예측(지금을 그림)이 같이 씁니다.
    /// </summary>
    public sealed class ServerClock
    {
        private double _tickMs = MazeRules.TICK_MS;
        private bool   _ready;
        /// <summary>서버 시각(ms) - 로컬 시각(ms) 추정값</summary>
        private double _offsetMs;

        public bool Ready => _ready;
        public long LatestTick { get; private set; } = -1;
        public double TickMs => _tickMs;

        public void Reset(double tickMs)
        {
            _tickMs = tickMs > 0 ? tickMs : MazeRules.TICK_MS;
            _ready = false;
            LatestTick = -1;
        }

        public void OnTick(long tick, long nowMs)
        {
            // 패킷마다 도착 시각이 흔들리므로 10% 씩만 따라갑니다. 크게 어긋나면 바로 맞춥니다.
            double target = tick * _tickMs - nowMs;
            if (!_ready || Math.Abs(target - _offsetMs) > 500)
            {
                _offsetMs = target;
                _ready = true;
            }
            else _offsetMs += (target - _offsetMs) * 0.1;
            LatestTick = tick;
        }

        /// <summary>지금 서버 틱 추정 (소수). 패킷이 끊겨도 너무 앞서 나가지 않게 합니다.</summary>
        public double Now(long nowMs) =>
            _ready ? Math.Min((nowMs + _offsetMs) / _tickMs, LatestTick + 10) : LatestTick;
    }

    /// <summary>
    /// [배운 내용 2] 캐릭터 위치 보간 (스냅샷 보간)
    ///
    /// 서버는 매 틱(33ms) UDP STATE 로 캐릭터의 칸 좌표를 보냅니다. 캐릭터는 스테이지마다 정해진 간격(150~250ms)으로
    /// 한 칸씩 나아가므로, 받은 좌표를 그대로 그리면 칸에서 칸으로 '툭툭' 순간이동하고 패킷이 늦거나 몰려 오면 더 튑니다.
    ///
    /// 그래서 서버 위치는 "지금"이 아니라 RENDER_DELAY_MS(100ms) 전의 서버 시각으로 그립니다.
    /// 100ms 늦게 그리면 다음 칸으로 옮겨 간 스냅샷이 이미 손에 있으므로,
    /// 이전 칸 → 다음 칸 사이를 한 칸 이동 시간에 걸쳐 선형 보간할 수 있습니다.
    ///  - 두 칸 이상 떨어진 변화(부딪혀서 출발점으로 돌아감)는 보간하지 않고 바로 옮깁니다.
    ///  - 화면에서는 P 키로 예측을 끄면 이 보간된 위치가 캐릭터로 그려지고,
    ///    예측이 켜져 있으면 예측과 1칸 이상 벌어질 때 "서버 확인 위치" 로 같이 보여 줍니다.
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
        private int _stepTicks = 6;

        /// <summary>지금 그리고 있는 서버 틱 (화면 표시용)</summary>
        public double RenderTick { get; private set; }
        public int    BufferedMoves => _changes.Count;
        public int    Teleports { get; private set; }

        public void Reset(int x, int y, int stepTicks)
        {
            _changes.Clear();
            _baseX = _lastX = x;
            _baseY = _lastY = y;
            _stepTicks = Math.Max(1, stepTicks);
        }

        /// <summary>STATE 에서 캐릭터 좌표를 받을 때 부릅니다. 오래된 틱은 호출 전에 걸러져 있습니다.</summary>
        public void Add(long tick, int x, int y)
        {
            if (x == _lastX && y == _lastY) return;
            _lastX = x; _lastY = y;
            _changes.Add((tick, x, y));

            // 화면이 한동안 안 그려졌어도 목록이 끝없이 늘지 않게 합니다
            while (_changes.Count > 64) Fold();
        }

        /// <summary>renderTick 시점에 그릴 위치 (칸 단위, 소수)</summary>
        public (double X, double Y) Sample(double renderTick)
        {
            RenderTick = renderTick;

            // 렌더 시각이 지나간 변화는 확정 위치로 접습니다
            while (_changes.Count > 0 && _changes[0].Tick <= renderTick) Fold();

            if (_changes.Count == 0) return (_baseX, _baseY);

            var next = _changes[0];
            int dist = Math.Abs(next.X - _baseX) + Math.Abs(next.Y - _baseY);
            if (dist != 1) return (_baseX, _baseY);   // 순간이동은 그 틱이 되면 바로 옮깁니다

            // 다음 칸에 도착한 틱까지 한 칸 이동 시간에 걸쳐 미끄러지듯 옮깁니다
            double start = next.Tick - _stepTicks;
            if (renderTick <= start) return (_baseX, _baseY);

            double t = Math.Clamp((renderTick - start) / _stepTicks, 0, 1);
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
