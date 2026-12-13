using System;
using System.Collections.Generic;
using System.Text;

namespace MazeEscape
{
    /// <summary>한 화면에 그릴 줄들. 줄마다 색이 다른 조각을 이어 붙일 수 있습니다.</summary>
    public sealed class Frame
    {
        public readonly List<List<(string Text, ConsoleColor Color)>> Lines = new();

        /// <summary>한 가지 색으로 된 한 줄</summary>
        public Frame Line(string text = "", ConsoleColor color = ConsoleColor.Gray)
        {
            Lines.Add(new List<(string, ConsoleColor)> { (text, color) });
            return this;
        }

        /// <summary>여러 색 조각으로 된 한 줄을 시작합니다. 이어서 Add 로 붙입니다.</summary>
        public List<(string Text, ConsoleColor Color)> NewLine()
        {
            var line = new List<(string, ConsoleColor)>();
            Lines.Add(line);
            return line;
        }
    }

    /// <summary>
    /// 콘솔 그리기
    ///
    ///  - 화면을 지우지 않고(Clear 하면 깜빡임) 0,0 부터 덮어씁니다.
    ///  - 줄마다 창 너비까지 공백을 채워 이전 글자가 남지 않게 합니다.
    ///  - 내용이 이전과 똑같으면 아예 그리지 않습니다.
    /// </summary>
    public static class Screen
    {
        private static string _lastSignature = "";
        private static int    _lastLineCount;
        private static int    _lastWidth;
        private static int    _lastHeight;

        public static void Invalidate()
        {
            _lastSignature = "";
            try { Console.Clear(); } catch { }
        }

        public static void Present(Frame frame)
        {
            int width, height;
            try { width = Math.Max(40, Console.WindowWidth - 1); }
            catch { width = 79; }
            // 윈도우 터미널은 버퍼 높이 = 창 높이라서, 창보다 아래 줄로 커서를 옮기면 예외가 납니다.
            // 그러면 프레임 전체를 못 그리므로 창에 들어가는 줄까지만 그립니다.
            try { height = Math.Max(10, Math.Min(Console.WindowHeight, Console.BufferHeight)); }
            catch { height = 30; }

            var sig = new StringBuilder();
            foreach (var line in frame.Lines)
            {
                foreach (var (text, color) in line) sig.Append((int)color).Append(text);
                sig.Append('\n');
            }
            string signature = sig.ToString();
            if (signature == _lastSignature && width == _lastWidth && height == _lastHeight) return;

            try
            {
                // 마지막 줄에 꽉 차게 쓰면 화면이 한 줄 밀려 올라가므로 창 높이 - 1 줄까지만 씁니다
                int total = Math.Min(Math.Max(frame.Lines.Count, _lastLineCount), height - 1);
                for (int i = 0; i < total; i++)
                {
                    Console.SetCursorPosition(0, i);
                    int used = 0;

                    if (i < frame.Lines.Count)
                    {
                        foreach (var (text, color) in frame.Lines[i])
                        {
                            string part = Cut(text, width - used, out int w);
                            if (part.Length == 0) continue;
                            Console.ForegroundColor = color;
                            Console.Write(part);
                            used += w;
                        }
                        Console.ResetColor();
                    }

                    if (used < width) Console.Write(new string(' ', width - used));
                }
            }
            catch
            {
                // 창이 너무 작으면 이번 프레임은 건너뜁니다
                return;
            }

            _lastSignature = signature;
            _lastLineCount = frame.Lines.Count;
            _lastWidth     = width;
            _lastHeight    = height;
        }

        /// <summary>한글처럼 두 칸을 차지하는 글자를 고려해 화면 너비로 셉니다.</summary>
        public static int CharWidth(char c) =>
            (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) ||
            (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) ||
            (c >= 0xFF01 && c <= 0xFF60) ? 2 : 1;

        public static int VisualWidth(string s)
        {
            int w = 0;
            foreach (char c in s) w += CharWidth(c);
            return w;
        }

        /// <summary>오른쪽을 공백으로 채워 화면 너비를 width 로 맞춥니다.</summary>
        public static string Pad(string s, int width)
        {
            int w = VisualWidth(s);
            return w >= width ? s : s + new string(' ', width - w);
        }

        private static string Cut(string s, int max, out int width)
        {
            s = s.Replace("\r", "").Replace("\n", " ");
            var sb = new StringBuilder();
            width = 0;
            foreach (char c in s)
            {
                int cw = CharWidth(c);
                if (width + cw > max) break;
                sb.Append(c);
                width += cw;
            }
            return sb.ToString();
        }
    }
}
