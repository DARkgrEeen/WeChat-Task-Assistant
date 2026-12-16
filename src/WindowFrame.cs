using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace WeChatTaskAssistant
{
    // Obtain one independent reference image of an already validated HWND.
    // Capture.cs checks visibility against the desktop before allowing OCR.
    internal static class WindowFrame
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        }

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software,
            uint flags, IntPtr levels, uint levelCount, uint sdkVersion, out IntPtr device,
            IntPtr featureLevel, IntPtr context);

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);

        private static GraphicsCaptureItem ItemForWindow(IntPtr window)
        {
            var factory = (IGraphicsCaptureItemInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            IntPtr item = factory.CreateForWindow(window, ref iid);
            if (item == IntPtr.Zero) throw new InvalidOperationException("无法获取窗口图像。");
            try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(item); }
            finally { Marshal.Release(item); }
        }

        private static IDirect3DDevice CreateDevice()
        {
            const int hardware = 1, warp = 5;
            const uint bgra = 0x20, sdk = 7;
            IntPtr native = IntPtr.Zero, dxgi = IntPtr.Zero, device = IntPtr.Zero;
            try
            {
                int hr = D3D11CreateDevice(IntPtr.Zero, hardware, IntPtr.Zero, bgra,
                    IntPtr.Zero, 0, sdk, out native, IntPtr.Zero, IntPtr.Zero);
                if (hr < 0)
                    Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, warp, IntPtr.Zero, bgra,
                        IntPtr.Zero, 0, sdk, out native, IntPtr.Zero, IntPtr.Zero));
                var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, ref iid, out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(device);
            }
            finally
            {
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
                if (native != IntPtr.Zero) Marshal.Release(native);
            }
        }

        internal static async Task<Bitmap> ReadAsync(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) throw new ArgumentException("窗口不可用。", nameof(hwnd));
            if (!GraphicsCaptureSession.IsSupported())
                throw new PlatformNotSupportedException("此系统不支持单窗口捕获。");
            var item = ItemForWindow(hwnd);
            var size = item.Size;
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 36000000)
                throw new InvalidOperationException("窗口图像尺寸不适合识别。");
            using (var device = CreateDevice())
            using (var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size))
            using (var session = pool.CreateCaptureSession(item))
            {
                if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
                    session.IsCursorCaptureEnabled = false;
                // Do not suppress the system capture border. A single buffer
                // stays checked out until the surface has been copied.
                var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                TypedEventHandler<Direct3D11CaptureFramePool, object> signal = (s, e) => arrived.TrySetResult(true);
                pool.FrameArrived += signal;
                try
                {
                    session.StartCapture();
                    if (await Task.WhenAny(arrived.Task, Task.Delay(1500)).ConfigureAwait(false) != arrived.Task)
                        throw new TimeoutException("等待窗口图像超时。");
                }
                finally { pool.FrameArrived -= signal; }
                using (var frame = pool.TryGetNextFrame())
                {
                    if (frame == null || frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                        throw new InvalidOperationException("窗口图像尺寸发生变化。");
                    using (var copy = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore)
                        .AsTask().ConfigureAwait(false))
                    {
                        if (copy.BitmapPixelFormat != BitmapPixelFormat.Bgra8 ||
                            copy.PixelWidth != size.Width || copy.PixelHeight != size.Height)
                            throw new InvalidOperationException("窗口图像格式发生变化。");
                        return ToBitmap(copy);
                    }
                }
            }
        }

        private static Bitmap ToBitmap(SoftwareBitmap source)
        {
            int width = source.PixelWidth, height = source.PixelHeight;
            byte[] buffer = new byte[checked(width * height * 4)];
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                source.CopyToBuffer(buffer.AsBuffer());
                var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(buffer, y * width * 4, IntPtr.Add(data.Scan0, y * data.Stride), width * 4);
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }
    }
}
