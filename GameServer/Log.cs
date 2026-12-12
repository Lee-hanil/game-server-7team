using System;

namespace MazeEscape
{
    /// <summary>여러 스레드가 동시에 찍어도 색이 섞이지 않게 한 줄씩 출력합니다.</summary>
    public static class Log
    {
        private static readonly object _lock = new();

        public static void Info(string msg)  => Write(ConsoleColor.Gray,   msg);
        public static void Good(string msg)  => Write(ConsoleColor.Green,  msg);
        public static void Warn(string msg)  => Write(ConsoleColor.Yellow, "[경고] " + msg);
        public static void Error(string msg) => Write(ConsoleColor.Red,    "[에러] " + msg);

        private static void Write(ConsoleColor color, string msg)
        {
            lock (_lock)
            {
                Console.ForegroundColor = color;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {msg}");
                Console.ResetColor();
            }
        }
    }
}
