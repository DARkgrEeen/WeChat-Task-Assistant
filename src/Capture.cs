using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace WeChatTaskAssistant
{
    // One explicit invocation captures one visible client rectangle. No window
    // handles, screen pixels, clipboard data or OCR engines are kept between calls.
    public static class Capture
    {
        private const string InstallOcr = "请在 Windows 设置的“时间和语言 → 语言和区域”中安装简体中文及光学字符识别组件，或手动新建任务。";
        private const string NotChat = "请先把要整理的微信或企业微信聊天窗口切到前台，再按快捷键。";
        private const string Obscured = "聊天窗口被遮挡、移出屏幕或刚刚发生变化。请关闭弹窗和悬浮窗，让整个聊天窗口可见后重试。";

        public static string LanguageStatus()
        {
            try
            {
                var lang = Chinese();
                if (lang != null && OcrEngine.TryCreateFromLanguage(lang) != null)
                    return "Windows 本地识别可用（" + lang.LanguageTag + "）";
            }
            catch (Exception) { }
            return InstallOcr;
        }

        private static Language Chinese()
        {
            return OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l =>
                l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                l.LanguageTag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase));
        }

        public static async Task<List<ChatLine>> ReadForegroundAsync()
        {
            // Get the pixels before yielding so a UI update cannot replace the
            // intended window between the hotkey and capture.
            using (var screen = Snapshot())
                return await RecognizeAsync(screen).ConfigureAwait(false);
        }

        public static Task<List<ChatLine>> RecognizeAsync(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");
            return Task.Run(async () =>
            {
                try
                {
                    var language = Chinese();
                    var engine = language == null ? null : OcrEngine.TryCreateFromLanguage(language);
                    if (engine == null) throw new InvalidOperationException(InstallOcr);
                    using (var pixels = new Pixels(image))
                    {
                        Rectangle area = pixels.ChatArea();
                        using (var input = MakeInput(image, area))
                        {
                            var result = await engine.RecognizeAsync(input).AsTask().ConfigureAwait(false);
                            var rows = pixels.Messages(result, area, (double)area.Width / input.PixelWidth,
                                                       (double)area.Height / input.PixelHeight);
                            if (rows.Count == 0)
                                throw new InvalidOperationException("没有识别到聊天文字。请放大聊天字体再试，或手动新建任务。");
                            return rows;
                        }
                    }
                }
                catch (InvalidOperationException) { throw; }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("Windows 文字识别失败，请调整微信窗口大小再试，或手动新建任务。", ex);
                }
            });
        }

        private static SoftwareBitmap MakeInput(Bitmap image, Rectangle area)
        {
            // Enlarge small desktop fonts, within the WinRT OCR dimension limit.
            double zoom = Math.Min(2.0, Math.Min(3600.0, OcrEngine.MaxImageDimension) /
                                         Math.Max(area.Width, area.Height));
            int w = Math.Max(1, (int)(area.Width * zoom)), h = Math.Max(1, (int)(area.Height * zoom));
            using (var scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(scaled))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(image, new Rectangle(0, 0, w, h), area, GraphicsUnit.Pixel);
                }
                using (var data = new Pixels(scaled))
                    return SoftwareBitmap.CreateCopyFromBuffer(data.Bytes.AsBuffer(),
                        BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
            }
        }

        private sealed class Pixels : IDisposable
        {
            internal readonly byte[] Bytes;
            private readonly int width, height;

            internal Pixels(Bitmap image)
            {
                width = image.Width;
                height = image.Height;
                if (width < 16 || height < 10 || (long)width * height > 36000000)
                    throw new InvalidOperationException("图片尺寸不适合识别，请截取包含文字的聊天区域。");
                Bytes = new byte[width * height * 4];
                var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
                                          PixelFormat.Format32bppArgb);
                try
                {
                    for (int i = 0; i < height; i++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, i * data.Stride), Bytes, i * width * 4, width * 4);
                }
                finally { image.UnlockBits(data); }
            }

            public void Dispose() { Array.Clear(Bytes, 0, Bytes.Length); }

            private int ColorAt(int x, int y)
            {
                int i = (y * width + x) * 4;
                return Bytes[i] | Bytes[i + 1] << 8 | Bytes[i + 2] << 16;
            }

            private static int Green(int c) { return (c >> 8) & 255; }
            private static bool Outgoing(int c)
            {
                int g = Green(c);
                return g > 80 && g - (c >> 16) > 24 && g - (c & 255) > 18;
            }

            // Accept only long, straight dividers. In particular, a single wide
            // speech bubble must not be mistaken for the top of the input box.
            private int Divider(bool vertical, int first, int last, int from, int to)
            {
                double best = 0.77;
                int found = -1;
                int step = Math.Max(1, (to - from) / 160);
                for (int p = first; p < last; p++)
                {
                    int hits = 0, total = 0, start = 0, end = 0;
                    for (int q = from; q < to; q += step)
                    {
                        total++;
                        int a = vertical ? ColorAt(p - 1, q) : ColorAt(q, p - 1);
                        int b = vertical ? ColorAt(p, q) : ColorAt(q, p);
                        int contrast = Math.Abs(Green(a) - Green(b));
                        if (contrast < 4 || Outgoing(a) || Outgoing(b)) continue;
                        hits++;
                        if (q < from + (to - from) / 10) start++;
                        if (q > to - (to - from) / 10) end++;
                    }
                    double score = (double)hits / total;
                    if (score >= best && start > total / 24 && end > total / 24)
                    {
                        best = score;
                        found = p;
                    }
                }
                return found;
            }

            internal Rectangle ChatArea()
            {
                if (width < 260 || height < 220) return new Rectangle(0, 0, width, height);
                int side = width >= 480 ? Divider(true, 110, width * 63 / 100,
                                                 height / 12, height * 9 / 10) : -1;
                int left = side >= 0 ? side + 1 : 0;
                int pad = Math.Max(2, (width - left) / 50);
                int top = Divider(false, 20, height / 4, left + pad, width - pad);
                int bottom = Divider(false, height / 2, height * 94 / 100, left + pad, width - pad);
                return Rectangle.FromLTRB(left, top >= 0 ? top + 1 : 0, width, bottom >= 0 ? bottom : height);
            }

            private int CommonColor(Rectangle r)
            {
                var histogram = new Dictionary<int, int>();
                int color = 0, most = 0;
                int dx = Math.Max(1, r.Width / 110), dy = Math.Max(1, r.Height / 60);
                for (int y = r.Top; y < r.Bottom; y += dy)
                    for (int x = r.Left; x < r.Right; x += dx)
                    {
                        int value = ColorAt(x, y);
                        int n;
                        histogram.TryGetValue(value, out n);
                        histogram[value] = ++n;
                        if (n > most) { most = n; color = value; }
                    }
                return color;
            }

            private sealed class Row
            {
                internal string Text;
                internal Rectangle Box;
                internal bool? Mine;
                internal int Background;
                internal bool Bubble;
            }

            private static readonly Regex TimeOnly = new Regex(
                @"^(?:今天|昨天|前天|星期[一二三四五六日天]|周[一二三四五六日天]|(?:\d{4}年)?\d{1,2}月\d{1,2}日)?(?:上午|下午|晚上|中午|凌晨)?(?:\d{1,2}[:：]\d{2})?$");

            internal List<ChatLine> Messages(OcrResult result, Rectangle area, double scaleX, double scaleY)
            {
                int canvas = CommonColor(area);
                var rows = new List<Row>();
                foreach (var line in result.Lines)
                {
                    var sb = new StringBuilder();
                    var box = Rectangle.Empty;
                    foreach (var word in line.Words)
                    {
                        var b = word.BoundingRect;
                        var r = Rectangle.FromLTRB(area.Left + (int)(b.Left * scaleX), area.Top + (int)(b.Top * scaleY),
                            area.Left + (int)Math.Ceiling(b.Right * scaleX), area.Top + (int)Math.Ceiling(b.Bottom * scaleY));
                        if (sb.Length > 0 && r.Left - box.Right > r.Height * .20 &&
                            sb[sb.Length - 1] < 128 && word.Text.Length > 0 && word.Text[0] < 128) sb.Append(' ');
                        sb.Append(word.Text);
                        box = box.IsEmpty ? r : Rectangle.Union(box, r);
                    }
                    box.Intersect(area);
                    string text = sb.ToString().Trim();
                    if (text.Length == 0 || box.Width < 1 || box.Height < 1) continue;
                    var sample = Rectangle.Inflate(box, 2, 2);
                    sample.Intersect(area);
                    int fill = CommonColor(sample);
                    bool green = Outgoing(fill);
                    bool bubble = green || Math.Abs(Green(fill) - Green(canvas)) >= 5;
                    double left = (double)(box.Left - area.Left) / area.Width;
                    double right = (double)(box.Right - area.Left) / area.Width;
                    bool? mine = null;
                    if (green) mine = true;
                    else if (left < .26 && right < .92) mine = false;
                    else if (right > .75 && left > .30) mine = true;
                    else if (!bubble && (TimeOnly.IsMatch(text.Replace(" ", "").Trim('.', '．', '·', '-', '—', '。')) ||
                                         text == "以下为新消息")) continue;
                    rows.Add(new Row { Text = text, Box = box, Background = fill, Mine = mine, Bubble = bubble });
                }
                var messages = new List<ChatLine>();
                Row previous = null;
                foreach (var row in rows.OrderBy(r => r.Box.Top).ThenBy(r => r.Box.Left))
                {
                    // A label can identify the next speaker, but is never a task by itself.
                    if (!row.Bubble) { previous=row; continue; }
                    string speaker = row.Mine == true ? "我" : row.Mine == false ? "对方" : "";
                    if (previous != null && row.Bubble && previous.Mine == row.Mine &&
                        row.Box.Top >= previous.Box.Bottom - 2 &&
                        row.Box.Top - previous.Box.Bottom <= row.Box.Height * 1.35 &&
                        Math.Abs(row.Box.Left - previous.Box.Left) <= row.Box.Height)
                    {
                        if (previous.Bubble && previous.Background == row.Background &&
                            Joined(previous.Box, row.Box, row.Background))
                        {
                            messages[messages.Count - 1].Text += row.Text;
                            previous = row;
                            continue;
                        }
                        // A short label just above the left bubble is often a group nickname.
                        if (!previous.Bubble && row.Mine == false && previous.Text.Length <= 18 &&
                            previous.Box.Height <= row.Box.Height && previous.Box.Height >= row.Box.Height / 2)
                        {
                            speaker = previous.Text;
                        }
                    }
                    messages.Add(new ChatLine { Text = row.Text, Speaker = speaker, Mine = row.Mine });
                    previous = row;
                }
                return messages;
            }

            private bool Joined(Rectangle a, Rectangle b, int color)
            {
                int x = Math.Max(0, Math.Min(a.Left, b.Left) - 2);
                for (int y = a.Bottom; y < b.Top; y++)
                    if (ColorAt(x, y) != color) return false;
                return true;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref Point p);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint command);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Rect r, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref Rect bounds, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback cb, IntPtr data);

        private static Rectangle VisibleArea(IntPtr window)
        {
            if (window == IntPtr.Zero || window != GetForegroundWindow() || IsIconic(window) || !IsWindowVisible(window))
                throw new InvalidOperationException(NotChat);
            uint pid;
            if (GetWindowThreadProcessId(window, out pid) == 0) throw new InvalidOperationException(NotChat);
            using (var p = Process.GetProcessById((int)pid))
            {
                switch (p.ProcessName.ToLowerInvariant())
                {
                    case "weixin": case "wechat": case "wecom": case "wxwork": break;
                    default: throw new InvalidOperationException(NotChat);
                }
            }
            Rect client, frame;
            var origin = Point.Empty;
            if (!GetClientRect(window, out client) || !ClientToScreen(window, ref origin) ||
                DwmGetWindowAttribute(window, 9, out frame, 16) != 0)
                throw new InvalidOperationException(Obscured);
            var area = Rectangle.Intersect(new Rectangle(origin.X, origin.Y, client.Right, client.Bottom),
                Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom));
            area.Inflate(-8, -8);  // exclude rounded corners and any underlying desktop
            if (area.Width < 220 || area.Height < 180)
                throw new InvalidOperationException("当前微信窗口过小，请展开聊天窗口后再试。");
            if ((long)area.Width * area.Height > 36000000)
                throw new InvalidOperationException("当前微信窗口过大，请缩小窗口后再试。");
            using(var unseen=new Region(area))
            using(var transform=new Matrix()) {
                if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                    delegate(IntPtr monitor, IntPtr dc, ref Rect bounds, IntPtr data)
                    {
                        unseen.Exclude(Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
                        return true;
                    }, IntPtr.Zero) || unseen.GetRegionScans(transform).Length!=0)
                    throw new InvalidOperationException(Obscured);
            }

            // Check only geometry of top-level windows above the target. Reject
            // overlaps conservatively, including popups owned by the same app.
            int count = 0;
            for (var h = GetWindow(window, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
            {
                if (++count > 1024) throw new InvalidOperationException(Obscured);
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                uint key, flags; byte alpha;
                if (GetLayeredWindowAttributes(h, out key, out alpha, out flags) && (flags & 2) != 0 && alpha == 0) continue;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) continue;
                Rect r;
                if (DwmGetWindowAttribute(h, 9, out r, 16) != 0 && !GetWindowRect(h, out r))
                    throw new InvalidOperationException(Obscured);
                if (r.Right > r.Left && r.Bottom > r.Top &&
                    area.IntersectsWith(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)))
                    throw new InvalidOperationException(Obscured);
            }
            if (window != GetForegroundWindow()) throw new InvalidOperationException(Obscured);
            return area;
        }

        private static Bitmap Snapshot()
        {
            IntPtr old = IntPtr.Zero;
            try
            {
                old = SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (old == IntPtr.Zero) old = SetThreadDpiAwarenessContext(new IntPtr(-3));
                if (old == IntPtr.Zero) throw new InvalidOperationException("无法确定屏幕缩放比例，请手动新建任务。");
                var window = GetForegroundWindow();
                var area = VisibleArea(window);
                // BitBlt does not guarantee an opaque alpha channel. RGB ensures
                // GDI+ will not discard such pixels when scaling the capture.
                var result = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
                try
                {
                    using (var g = Graphics.FromImage(result))
                        g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                    if (VisibleArea(window) != area) throw new InvalidOperationException(Obscured);
                    return result;
                }
                catch { result.Dispose(); throw; }
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法安全截取微信窗口。请切回微信重试，或手动新建任务。", ex);
            }
            finally
            {
                if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old);
            }
        }
    }
}
