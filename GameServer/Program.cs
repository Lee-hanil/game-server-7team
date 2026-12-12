using System;
using System.Threading.Tasks;

namespace MazeEscape
{
    public static class Program
    {
        public static async Task Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("==============================================");
            Console.WriteLine("   7team 2인 협동 미로 탈출 - 게임 서버");
            Console.WriteLine("==============================================");
            Console.ResetColor();
            Console.WriteLine();

            StudentConfig.Verify();

            var server = new GameServer();

            try
            {
                await server.StartAsync();
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[서버 종료] {ex.GetType().Name} : {ex.Message}");
                Console.ResetColor();
                Console.WriteLine();
                Console.WriteLine("엔터를 누르면 창이 닫힙니다.");
                Console.ReadLine();
            }
        }
    }
}
