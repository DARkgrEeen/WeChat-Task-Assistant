using System;
using System.Drawing;

namespace WeChatTaskAssistant
{
    internal static class ScreenMatchTests
    {
        static readonly Rectangle Crop = new Rectangle(13, 31, 420, 260);

        static void Require(bool condition, string reason)
        {
            if (!condition) throw new Exception("Screen matching: " + reason);
        }

        static void Reject(Bitmap frame, Bitmap screen, Rectangle crop, string reason)
        {
            try
            {
                using (var unexpected = Capture.MatchVisible(frame, screen, crop)) { }
            }
            catch (InvalidOperationException) { return; }
            throw new Exception("Screen matching accepted " + reason);
        }

        public static void Run()
        {
            var area=new Rectangle(-120,40,240,200);
            Require(Capture.OnScreens(area,new[]{new Rectangle(-1920,0,1920,1080),new Rectangle(0,0,1920,1080)}),"adjacent monitors");
            Require(!Capture.OnScreens(area,new[]{new Rectangle(-1920,0,1900,1080),new Rectangle(0,0,1920,1080)}),"monitor gap");
            var view=new Capture.View {Pid=9,Area=area,Frame=new Rectangle(-133,9,454,309),Bounds=new Rectangle(-140,5,468,320)};
            Require(view.Crop(view.Frame.Size)==new Rectangle(13,31,240,200),"negative coordinate alignment");
            Require(view.Crop(view.Bounds.Size)==new Rectangle(20,35,240,200),"frame with invisible border");
            Require(view.SameWindow(view) && !view.SameWindow(new Capture.View {Pid=9,Area=area,Frame=view.Frame,Bounds=area}),
                "geometry must stay stable");
            try { view.Crop(new Size(980,1080));throw new Exception("Unexpected window size accepted"); }
            catch(InvalidOperationException e) { Require(e.Message.Contains("W07"),"unknown frame error"); }
            using (var frame = new Bitmap(454, 309))
            {
                var paper = Color.FromArgb(205, 213, 221);
                var ink = Color.FromArgb(20, 38, 62);
                using (var g = Graphics.FromImage(frame))
                using (var background = new SolidBrush(paper))
                using (var pen = new SolidBrush(ink))
                {
                    g.Clear(Color.Magenta);
                    g.TranslateTransform(Crop.X, Crop.Y);
                    g.FillRectangle(background, 0, 0, Crop.Width, Crop.Height);
                    // Draw a series of glyph-like strokes without any system fonts.
                    for (int x = 32; x < 380; x += 24)
                    {
                        g.FillRectangle(pen, x, 92, 4, 24);
                        g.FillRectangle(pen, x, 98, 16, 4);
                    }
                }
                using (var screen = frame.Clone(Crop, frame.PixelFormat))
                {
                    // An inclusive eight-level channel difference is still a match.
                    var tint = Color.FromArgb(paper.R + 8, paper.G - 8, paper.B + 8);
                    using (var g = Graphics.FromImage(screen))
                    using (var brush = new SolidBrush(tint))
                        g.FillRectangle(brush, 50, 160, 140, 48);
                    using (var match = Capture.MatchVisible(frame, screen, Crop))
                    {
                        Require(match != frame && match != screen && match.Size == screen.Size,
                            "expected a new result matching the screen crop dimensions");
                        Require(match.GetPixel(33, 96).ToArgb() == ink.ToArgb(), "incorrect crop offset");
                        Require(match.GetPixel(100, 184).ToArgb() == paper.ToArgb(),
                            "matched pixels must come from the window frame");
                    }
                    Require(screen.GetPixel(100, 184).ToArgb() == tint.ToArgb(), "modified the screen");

                    var overlay = new Rectangle(168, 72, 80, 64);
                    using (var g = Graphics.FromImage(screen)) g.FillRectangle(Brushes.Red, overlay);
                    using (var match = Capture.MatchVisible(frame, screen, Crop))
                    {
                        for (int y = overlay.Top; y < overlay.Bottom; ++y)
                            for (int x = overlay.Left; x < overlay.Right; ++x)
                            {
                                int pixel = match.GetPixel(x, y).ToArgb() & 0xffffff;
                                Require(pixel != 0xff0000 && pixel != (ink.ToArgb() & 0xffffff),
                                    "overlay or concealed strokes leaked into OCR input");
                            }
                        Require(match.GetPixel(33, 96).ToArgb() == ink.ToArgb(), "lost unaffected text");
                    }
                    Require(frame.GetPixel(Crop.X + 177, Crop.Y + 96).ToArgb() == ink.ToArgb(),
                        "modified the original window frame");
                    Require(screen.GetPixel(177, 96).ToArgb() == Color.Red.ToArgb(),
                        "modified the overlay on the original screen");

                    Reject(frame, screen, new Rectangle(-1, 0, Crop.Width, Crop.Height), "negative origin");
                    Reject(frame, screen, new Rectangle(35, 0, Crop.Width, Crop.Height), "crop past right edge");
                    Reject(frame, screen, new Rectangle(0, 50, Crop.Width, Crop.Height), "crop past bottom edge");
                    Reject(frame, screen, new Rectangle(Crop.X, Crop.Y, Crop.Width - 1, Crop.Height),
                        "mismatched dimensions");
                    using (var g = Graphics.FromImage(screen)) g.Clear(Color.Red);
                    Reject(frame, screen, Crop, "complete screen mismatch");
                }
            }
        }
    }
}
