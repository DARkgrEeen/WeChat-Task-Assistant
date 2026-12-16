using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace WeChatTaskAssistant
{
    public static partial class Capture
    {
        private const string Moved = "截图时微信窗口移动、缩放或失去了焦点。请等画面稳定后再按快捷键。（W04）";
        private const string LayoutError = "无法确定微信窗口边界。请还原窗口后再试。（W01）";
        private const string ScreenError = "微信窗口有一部分在屏幕外，或跨过了显示器之间的空隙。请将窗口移至一块屏幕内。（W02）";
        private const string Covered = "微信画面与屏幕上可见的内容差异过大。请收起覆盖聊天区的浮窗，停止滚动后再试。（W03）";
        private const string CaptureUnavailable = "检测到置顶图层，Windows 未能单独获取微信画面。请关闭悬浮工具后重试。可在「使用与设置」查看版本。（W05）";

        // All coordinates in this type are physical desktop pixels. Do not hold
        // a thread DPI setting over an await or change the process-wide setting.
        private sealed class DpiScope : IDisposable
        {
            readonly IntPtr old;
            public DpiScope()
            {
                old = SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (old == IntPtr.Zero) old = SetThreadDpiAwarenessContext(new IntPtr(-3));
                if (old == IntPtr.Zero) throw new InvalidOperationException("无法确定屏幕缩放比例，请手动新建任务。（W06）");
            }
            public void Dispose() { SetThreadDpiAwarenessContext(old); }
        }

        internal sealed class View
        {
            internal uint Pid;
            internal Rectangle Bounds, Frame, Client, Area;
            internal bool HasOverlap;

            internal bool SameWindow(View other)
            {
                return other != null && Pid == other.Pid && Bounds == other.Bounds && Frame == other.Frame &&
                       Client == other.Client && Area == other.Area;
            }

            // Different Windows/renderer combinations include different borders.
            // Never stretch or guess an offset for an unknown capture size.
            internal Rectangle Crop(Size pixels)
            {
                foreach (var box in new[]{Frame,Bounds,Client})
                    if (box.Size == pixels && box.Contains(Area))
                        return new Rectangle(Area.X-box.X, Area.Y-box.Y, Area.Width, Area.Height);
                throw new InvalidOperationException("微信窗口与系统返回的画面尺寸不一致。请还原窗口，移到一个屏幕内重试。（W07）");
            }
        }

        internal static bool OnScreens(Rectangle area, IEnumerable<Rectangle> displays)
        {
            using(var unseen=new Region(area))
            using(var transform=new Matrix()) {
                foreach(var display in displays) unseen.Exclude(display);
                return unseen.GetRegionScans(transform).Length==0;
            }
        }

        private static Rectangle Box(Rect r) { return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom); }

        // An overlapping bounding box is only a reason to use isolated capture.
        // Even a full-screen click-through window can be entirely transparent.
        private static bool MayOverlap(IntPtr window, Rectangle area)
        {
            int count=0;
            for (var h = GetWindow(window,3); h != IntPtr.Zero; h = GetWindow(h,3))
            {
                if (++count > 1024) return true;
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                uint key,flags; byte alpha;
                if (GetLayeredWindowAttributes(h,out key,out alpha,out flags) && (flags&2)!=0 && alpha==0) continue;
                int cloaked;
                if (DwmGetWindowAttribute(h,14,out cloaked,4)==0 && cloaked!=0) continue;
                Rect r;
                if (DwmGetWindowAttribute(h,9,out r,16)!=0 && !GetWindowRect(h,out r)) return true;
                if (r.Right > r.Left && r.Bottom > r.Top && area.IntersectsWith(Box(r))) return true;
            }
            return false;
        }

        private static View Inspect(IntPtr window, View before)
        {
            uint pid;
            if (window == IntPtr.Zero || window != GetForegroundWindow() || IsIconic(window) ||
                !IsWindowVisible(window) || GetWindowThreadProcessId(window,out pid)==0)
                throw new InvalidOperationException(before==null ? NotChat : Moved);
            if (before==null)
            {
                using (var process = Process.GetProcessById((int)pid))
                {
                    switch (process.ProcessName.ToLowerInvariant())
                    {
                        case "weixin": case "wechat": case "wecom": case "wxwork": break;
                        default: throw new InvalidOperationException(NotChat);
                    }
                }
            }

            Rect client, frame, bounds;
            var origin = Point.Empty;
            if (!GetClientRect(window,out client) || !ClientToScreen(window,ref origin) ||
                !GetWindowRect(window,out bounds) || DwmGetWindowAttribute(window,9,out frame,16)!=0)
                throw new InvalidOperationException(LayoutError);
            var view = new View {Pid=pid, Frame=Box(frame), Bounds=Box(bounds),
                Client=new Rectangle(origin.X,origin.Y,client.Right,client.Bottom)};
            var area=Rectangle.Intersect(view.Client,view.Frame);
            area.Inflate(-8,-8);
            view.Area=area;
            if (before!=null && !before.SameWindow(view)) throw new InvalidOperationException(Moved);
            if (area.Width<220 || area.Height<180)
                throw new InvalidOperationException("当前微信窗口过小，请展开聊天窗口后再试。");
            if ((long)view.Bounds.Width*view.Bounds.Height>36000000 || (long)area.Width*area.Height>36000000)
                throw new InvalidOperationException("当前微信窗口过大，请缩小窗口后再试。");
            var displays=new List<Rectangle>();
            if (!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,
                delegate(IntPtr monitor,IntPtr dc,ref Rect rect,IntPtr data) {
                    displays.Add(Box(rect));return true;
                },IntPtr.Zero) || displays.Count==0)
                throw new InvalidOperationException("无法读取显示器边界，请重新连接显示器后再试。（W08）");
            if(!OnScreens(area,displays))throw new InvalidOperationException(ScreenError);
            view.HasOverlap=MayOverlap(window,area);
            if(window!=GetForegroundWindow())throw new InvalidOperationException(Moved);
            return view;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest,int x,int y,int w,int h,
            IntPtr source,int sx,int sy,uint op);

        // Include layered windows in the comparison image. Never feed a screen
        // grab with potential overlays directly into the recognition engine.
        private static Bitmap ReadScreen(Rectangle area)
        {
            var bitmap = new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
            try {
                using(var g=Graphics.FromImage(bitmap)) {
                    var dest=g.GetHdc();
                    try {
                        var source=GetDC(IntPtr.Zero);
                        if(source==IntPtr.Zero)throw new InvalidOperationException(LayoutError);
                        try {
                            // SRCCOPY | CAPTUREBLT
                            if(!BitBlt(dest,0,0,area.Width,area.Height,source,area.X,area.Y,0x40CC0020))
                                throw new InvalidOperationException("Windows 未能读取当前画面，请切回微信后重试。（W09）");
                        } finally { ReleaseDC(IntPtr.Zero,source); }
                    } finally { g.ReleaseHdc(dest); }
                }
                return bitmap;
            } catch { bitmap.Dispose();throw; }
        }

        private static async Task<Bitmap> SnapshotAsync(IntPtr window)
        {
            try {
                View start;
                using(new DpiScope()) {
                    start=Inspect(window,null);
                    if(!start.HasOverlap) {
                        var direct=ReadScreen(start.Area);
                        try {
                            if(!Inspect(window,start).HasOverlap) return direct;
                        } catch { direct.Dispose();throw; }
                        direct.Dispose();
                    }
                }
                Bitmap frame;
                try {
                    using(new DpiScope()) { Inspect(window,start); }
                    frame=await WindowFrame.ReadAsync(window).ConfigureAwait(false);
                } catch(Exception ex) {
                    using(new DpiScope()) { Inspect(window,start); }
                    throw new InvalidOperationException(CaptureUnavailable+"  "+ex.GetType().Name+" 0x"+ex.HResult.ToString("X8"),ex);
                }
                using(frame)
                using(new DpiScope()) {
                    Inspect(window,start);
                    var crop=start.Crop(frame.Size);
                    using(var visible=ReadScreen(start.Area)) {
                        Inspect(window,start);
                        return MatchVisible(frame,visible,crop);
                    }
                }
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法安全截取微信窗口。请切回微信重试。（W10）",ex);
            }
        }

        // A frame can include content under an opaque overlay. Require agreement
        // with the visible screen. Erase whole tiles containing any changed pixel
        // before OCR, and discard the sample if the two captures disagree widely.
        internal static Bitmap MatchVisible(Bitmap windowFrame,Bitmap visibleScreen,Rectangle crop)
        {
            if(crop.Size!=visibleScreen.Size || !new Rectangle(Point.Empty,windowFrame.Size).Contains(crop))
                throw new InvalidOperationException(LayoutError);
            int w=crop.Width,h=crop.Height;
            const int tile=8;
            var result=new Bitmap(w,h,PixelFormat.Format32bppRgb);
            try {
                using(var target=new Pixels(windowFrame))
                using(var screen=new Pixels(visibleScreen)) {
                    int changed=0;
                    for(int top=0;top<h;top+=tile)
                    for(int left=0;left<w;left+=tile) {
                        int right=Math.Min(w,left+tile),bottom=Math.Min(h,top+tile);
                        bool differs=false;
                        for(int y=top;y<bottom && !differs;y++) {
                            int a=((y+crop.Top)*windowFrame.Width+crop.Left+left)*4;
                            int b=(y*w+left)*4;
                            for(int x=left;x<right;x++,a+=4,b+=4) {
                                if(Math.Abs(target.Bytes[a]-screen.Bytes[b])>8 ||
                                   Math.Abs(target.Bytes[a+1]-screen.Bytes[b+1])>8 ||
                                   Math.Abs(target.Bytes[a+2]-screen.Bytes[b+2])>8) {
                                    differs=true;break;
                                }
                            }
                        }
                        if(!differs)continue;
                        changed+=(right-left)*(bottom-top);
                        if(changed>w*h/3) throw new InvalidOperationException(Covered);
                        for(int y=top;y<bottom;y++) {
                            int offset=((y+crop.Top)*windowFrame.Width+crop.Left+left)*4;
                            for(int x=left;x<right;x++,offset+=4)
                                target.Bytes[offset]=target.Bytes[offset+1]=target.Bytes[offset+2]=226;
                        }
                    }
                    var data=result.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                    try {
                        for(int y=0;y<h;y++)
                            Marshal.Copy(target.Bytes,((y+crop.Top)*windowFrame.Width+crop.Left)*4,
                                IntPtr.Add(data.Scan0,y*data.Stride),w*4);
                    } finally { result.UnlockBits(data); }
                }
                return result;
            } catch { result.Dispose();throw; }
        }
    }
}
