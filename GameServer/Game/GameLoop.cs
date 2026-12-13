using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MazeEscape
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [배운 내용 3] 서버 권위 + 틱 루프
    ///
    ///  게임 상태(방, 위치, 코인, 사망, 클리어)는 이 스레드 하나만 바꿉니다.
    ///  TCP·UDP 수신 스레드는 상태를 직접 건드리지 않고 Post() 로 "할 일" 을 넣기만 합니다.
    ///  그래서 잠금(lock) 없이도 두 명의 입력이 섞이지 않고, 판정 순서가 항상 같습니다.
    ///
    ///  한 틱(33ms, 초당 30번)에 하는 일
    ///    1. 쌓인 할 일 처리 (방 만들기·입장·나가기, 이동 입력 넣기)
    ///    2. 방마다 이동 입력을 판정 (벽 → 장애물 → 코인 → 종점)
    ///    3. 방마다 두 명의 위치를 UDP STATE 로 전송
    /// ═══════════════════════════════════════════════
    /// </summary>
    public sealed class GameLoop
    {
        private readonly ConcurrentQueue<Action> _commands = new();
        private readonly Stopwatch _clock = new();
        private Thread? _thread;

        private long _tick;
        private double _ticksPerSecond;

        /// <summary>지금까지 돈 틱 수</summary>
        public long Tick => Interlocked.Read(ref _tick);

        /// <summary>최근 1초 동안 실제로 돈 틱 수 (목표 30)</summary>
        public double TicksPerSecond => Volatile.Read(ref _ticksPerSecond);

        /// <summary>서버가 켜진 뒤 지난 시간(ms). 게임 판정의 시계입니다.</summary>
        public long NowMs => _clock.ElapsedMilliseconds;

        /// <summary>다른 스레드에서 게임 상태를 바꾸고 싶을 때 씁니다. 다음 틱 시작에 실행됩니다.</summary>
        public void Post(Action action) => _commands.Enqueue(action);

        /// <summary>
        /// 윈도우는 타이머 간격이 기본 15.6ms 라서 Thread.Sleep(1) 이 최대 15ms 를 잡니다.
        /// 그러면 33ms 틱이 31~47ms 로 들쭉날쭉해지므로, 서버가 도는 동안 타이머 간격을 1ms 로 줄입니다.
        /// (게임 서버에서 흔히 쓰는 방법. 맥·리눅스는 원래 1ms 단위라 필요 없음)
        /// </summary>
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);

        public void Start()
        {
            if (OperatingSystem.IsWindows())
            {
                try { timeBeginPeriod(1); } catch { /* 없으면 기본 간격으로 돕니다 */ }
            }

            _clock.Start();
            _thread = new Thread(Run) { IsBackground = true, Name = "GameLoop" };
            _thread.Start();
            Log.Good($"[틱 루프] {MazeRules.TICK_MS}ms 간격 (초당 {1000 / MazeRules.TICK_MS}번) 으로 시작");
        }

        private void Run()
        {
            long next = _clock.ElapsedMilliseconds;
            long rateStart = next;
            int rateCount = 0;

            while (true)
            {
                long now = _clock.ElapsedMilliseconds;
                if (now < next)
                {
                    Thread.Sleep(1);
                    continue;
                }

                // 다음 틱 시각을 "이번 예정 시각 + 33ms" 로 잡아서 평균 간격이 밀리지 않게 합니다.
                // 너무 많이 밀렸으면(서버가 멈췄다 깨어난 경우 등) 따라잡지 않고 지금부터 다시 셉니다.
                next += MazeRules.TICK_MS;
                if (now - next > 500) next = now + MazeRules.TICK_MS;

                RunOneTick(now);

                rateCount++;
                if (now - rateStart >= 1000)
                {
                    Volatile.Write(ref _ticksPerSecond, rateCount * 1000.0 / (now - rateStart));
                    rateStart = now;
                    rateCount = 0;
                }
            }
        }

        private void RunOneTick(long now)
        {
            // 1. 다른 스레드가 넣어 둔 일 처리
            while (_commands.TryDequeue(out Action? cmd))
            {
                try { cmd(); }
                catch (Exception ex) { Log.Error($"[틱 루프] 명령 처리 중 오류 : {ex}"); }
            }

            // 2~3. 방마다 판정 + 위치 전송
            try { RoomManager.Tick(now, Tick); }
            catch (Exception ex) { Log.Error($"[틱 루프] 판정 중 오류 : {ex}"); }

            Interlocked.Increment(ref _tick);
        }
    }
}
