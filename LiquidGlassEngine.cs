using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SkeuoPlayer
{
    /// <summary>
    /// 液态玻璃核心引擎（WinForms 毛玻璃背景，.NET 6+ / .NET 11 可用）
    /// 修复要点（相对原版）：
    /// 1) 抓屏返回“纯黑帧”时不再当作有效背景：IsEffectivelyBlack 检测后丢弃并走纯色降级，
    ///    彻底消除“WDA_EXCLUDEFROMCAPTURE 抓到黑图 → 整块黑背景”的黑块问题。
    /// 2) 连续多次抓到黑帧后自动关闭实时抓屏（_liveCaptureSupported=false 且撤销 affinity），
    ///    避免在不支持的机器上反复抓黑、反复重绘。
    /// 3) DrawBackground 增加黑帧兜底：即便外部塞进来的 frame 是黑图也退化成主题纯色，
    ///    保证浅色/深色模式下始终有可辨识底色，图标前景才有对比度。
    /// </summary>
    public sealed class LiquidGlassEngine : IDisposable
    {
        #region Native API

        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize, dwMajorVersion, dwMinorVersion, dwBuildNumber, dwPlatformId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] szCSDVersion;
            public ushort wServicePackMajor, wServicePackMinor; public short wSuiteMask; public byte wProductType, wReserved;
        }

        [DllImport("ntdll.dll")] private static extern int RtlGetVersion(ref OSVERSIONINFOEX lpVersionInformation);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDC, IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdc, int x, int y, int w, int h, IntPtr hdcSrc, int x1, int y1, int rop);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDC);

        private const int SRCCOPY = 0x00CC0020;
        private const uint WDA_NONE = 0x00000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        #endregion

        private readonly Form _form;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly object _backdropLock = new object();
        private Bitmap _backdrop;
        private bool _enabled;
        private bool _liveCaptureSupported;
        private bool _capturing;
        private int _lastTick;
        private int _blackFrameStreak;   // 连续抓到黑帧计数
        private bool _disposed;

        /// <summary>连续多少帧全黑后判定该机不支持实时抓屏，降级纯色</summary>
        private const int MaxBlackFrameStreak = 3;

        /// <summary>是否已开启</summary>
        public bool Enabled => _enabled;

        /// <summary>模糊后的背景图快照（可能为 null，此时 DrawBackground 使用纯色降级）</summary>
        public Image Backdrop
        {
            get
            {
                lock (_backdropLock)
                {
                    return _backdrop;
                }
            }
        }

        public event Action BackdropUpdated;

        public LiquidGlassEngine(Form targetForm)
        {
            _form = targetForm ?? throw new ArgumentNullException(nameof(targetForm));
            _liveCaptureSupported = CheckLiveCaptureSupport();

            _timer = new System.Windows.Forms.Timer { Interval = 80 };
            _timer.Tick += (s, e) =>
            {
                if (!_enabled || _disposed) return;
                if (unchecked(Environment.TickCount - _lastTick) < 75) return;
                CaptureOnce();
            };

            _form.ResizeEnd += (s, e) => RequestRefresh();
            _form.Move += (s, e) => RequestRefresh();
        }

        private static bool CheckLiveCaptureSupport()
        {
            try
            {
                var v = new OSVERSIONINFOEX { dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEX)) };
                return RtlGetVersion(ref v) == 0 && v.dwBuildNumber >= 19041;
            }
            catch { return false; }
        }

        public void Enable()
        {
            if (_enabled || _disposed) return;
            _enabled = true;
            _blackFrameStreak = 0;
            _timer.Start();
            CaptureOnce();
        }

        public void Disable()
        {
            if (!_enabled) return;
            _enabled = false;
            _timer.Stop();
            // 确保窗口始终处于可被截图/录制的状态
            ApplyCaptureExclusion(false);
        }

        public void Toggle() { if (_enabled) Disable(); else Enable(); }

        public void RequestRefresh()
        {
            if (_enabled && !_disposed && unchecked(Environment.TickCount - _lastTick) > 80)
                CaptureOnce();
        }

        private void CaptureOnce()
        {
            if (_capturing || _disposed || !_enabled) return;
            if (!_form.IsHandleCreated || !_form.Visible || _form.WindowState == FormWindowState.Minimized) return;

            Rectangle screenBounds;
            try { screenBounds = _form.RectangleToScreen(_form.ClientRectangle); }
            catch { return; }
            if (screenBounds.Width < 16 || screenBounds.Height < 16) return;

            _capturing = true;
            _lastTick = Environment.TickCount;
            Bitmap raw = null;

            try
            {
                // 只在抓图这一瞬间临时把窗口移出画面，抓完立刻恢复；
                // 不持久化 WDA_EXCLUDEFROMCAPTURE，否则系统截图/录屏会把整个窗口判为不可捕获。
                bool aff = _liveCaptureSupported && ApplyCaptureExclusion(true);
                try
                {
                    DwmFlush();
                    raw = GrabScreen(screenBounds);
                }
                catch
                {
                    raw = null;
                }
                if (aff) ApplyCaptureExclusion(false);

                // 实时抓屏失败或抓到黑帧 -> 回退直接抓屏
                if (raw == null || IsEffectivelyBlack(raw))
                {
                    raw?.Dispose();
                    raw = GrabScreen(screenBounds);
                }

                // 仍然失败或黑帧：计数并在超阈值后彻底放弃实时抓屏，交回纯色降级
                if (raw == null || IsEffectivelyBlack(raw))
                {
                    raw?.Dispose();
                    raw = null;
                    _blackFrameStreak++;
                    if (_blackFrameStreak >= MaxBlackFrameStreak)
                        _liveCaptureSupported = false;
                    // 丢弃黑帧：不写入 _backdrop，DrawBackground 会走纯色降级
                    return;
                }

                _blackFrameStreak = 0;

                using (raw)
                {
                    var blurred = Blur(raw, Math.Max(4, raw.Width / 48));
                    Bitmap old;
                    lock (_backdropLock)
                    {
                        old = _backdrop;
                        _backdrop = blurred;
                    }
                    if (old != null && !ReferenceEquals(old, blurred))
                        old.Dispose();
                }

                try
                {
                    if (_form.IsHandleCreated && !_form.IsDisposed)
                        _form.BeginInvoke(new Action(() => { try { _form.Invalidate(true); } catch { } }));
                }
                catch { }

                BackdropUpdated?.Invoke();
            }
            catch { }
            finally { _capturing = false; }
        }

        /// <summary>把抓屏位图强制变成不透明（alpha=255），修复 BitBlt 不写 alpha 导致的透明黑块</summary>
        private static Bitmap EnsureOpaque(Image src, int w, int h)
        {
            var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(result))
                {
                    // 用 SourceOver 把 RGB 画进来（此时 src alpha=0，画到透明画布上；下面再补 alpha）
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImage(src, 0, 0, w, h);
                }
                // LockBits 逐像素把 alpha 置 255，RGB 保持不变（用 Marshal，无需 unsafe 编译开关）
                var rect = new Rectangle(0, 0, w, h);
                var data = result.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = data.Stride;
                    byte[] line = new byte[stride];
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr rowPtr = IntPtr.Add(data.Scan0, y * stride);
                        Marshal.Copy(rowPtr, line, 0, stride);
                        for (int x = 3; x < stride; x += 4) // BGRA: 每像素 alpha 在偏移 3
                            line[x] = 255;
                        Marshal.Copy(line, 0, rowPtr, stride);
                    }
                }
                finally { result.UnlockBits(data); }
            }
            catch
            {
                result.Dispose();
                throw;
            }
            return result;
        }

        /// <summary>采样判断位图是否“几乎全黑/全透明”——抓屏失败（WDA 读黑、alpha=0）都不能当背景用</summary>
        private static bool IsEffectivelyBlack(Bitmap bmp)
        {
            if (bmp == null) return true;
            try
            {
                int w = bmp.Width, h = bmp.Height;
                if (w < 4 || h < 4) return true;
                // 3x3 网格采样，避免全图像素遍历开销
                int samples = 0, invalid = 0;
                for (int gy = 1; gy <= 3; gy++)
                {
                    for (int gx = 1; gx <= 3; gx++)
                    {
                        int px = Math.Min(w - 1, w * gx / 4);
                        int py = Math.Min(h - 1, h * gy / 4);
                        Color c = bmp.GetPixel(px, py);
                        samples++;
                        // 透明（alpha 过低）或近黑像素都视为无效帧
                        if (c.A <= 8 || (c.R <= 12 && c.G <= 12 && c.B <= 12))
                            invalid++;
                    }
                }
                // 采样点绝大多数无效即判定黑帧
                return samples > 0 && invalid >= samples - 1;
            }
            catch { return true; }
        }

        private static Bitmap GrabScreen(Rectangle r)
        {
            IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                screen = GetDC(IntPtr.Zero);
                if (screen == IntPtr.Zero) return null;
                mem = CreateCompatibleDC(screen);
                bmp = CreateCompatibleBitmap(screen, r.Width, r.Height);
                if (bmp == IntPtr.Zero || mem == IntPtr.Zero) return null;
                old = SelectObject(mem, bmp);
                BitBlt(mem, 0, 0, r.Width, r.Height, screen, r.X, r.Y, SRCCOPY);
                // 关键修复：BitBlt 不写 alpha 通道，FromHbitmap 得到的 32bpp 位图 alpha=0（全透明黑），
                // 直接当背景画会出现“黑块”。这里强制把 alpha 补成 255 变成不透明，颜色才正确。
                using (var grabbed = Image.FromHbitmap(bmp))
                {
                    return EnsureOpaque(grabbed, r.Width, r.Height);
                }
            }
            catch { return null; }
            finally
            {
                if (mem != IntPtr.Zero) { if (old != IntPtr.Zero) SelectObject(mem, old); DeleteDC(mem); }
                if (bmp != IntPtr.Zero) DeleteObject(bmp);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        /// <summary>低分辨率采样再放大，得到平滑毛玻璃</summary>
        private static Bitmap Blur(Bitmap src, int downscale)
        {
            int w = Math.Max(8, src.Width / downscale);
            int h = Math.Max(8, src.Height / downscale);
            using var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, 0, 0, w, h);
            }

            var result = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(small, 0, 0, src.Width, src.Height);
            }
            return result;
        }

        /// <summary>
        /// 在指定区域绘制玻璃背景：模糊底图 + 主题色调 + 顶部高光。
        /// 底图按整客户区（fullBounds）对齐取源子矩形，避免每个子面板把整幅背景各自拉伸造成的重复/拼接；
        /// 高光与压暗渐变同样以整客户区为基准，跨面板连续过渡。
        /// </summary>
        public void DrawBackground(Graphics g, Rectangle bounds, Rectangle fullBounds, Color tint, float tintAlpha, bool dark)
        {
            if (g == null || bounds.Width <= 0 || bounds.Height <= 0 || _disposed) return;
            if (fullBounds.Width <= 0 || fullBounds.Height <= 0) fullBounds = bounds;

            Bitmap frame;
            lock (_backdropLock)
            {
                frame = _backdrop;
            }

            // 兜底：黑帧一律当作无效背景，退化成主题纯色（消除黑块）
            bool frameUsable = frame != null && !IsEffectivelyBlack(frame);

            var prev = g.InterpolationMode;
            if (frameUsable)
            {
                try
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    // 背景帧对应整客户区；按比例取与 bounds 对应的源子矩形，
                    // 让各面板显示的是同一张连续背景的对应局部，而不是整幅背景被压进各自面板。
                    float sx = frame.Width / (float)fullBounds.Width;
                    float sy = frame.Height / (float)fullBounds.Height;
                    var src = new RectangleF(bounds.X * sx, bounds.Y * sy, bounds.Width * sx, bounds.Height * sy);
                    g.DrawImage(frame, bounds, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel);
                }
                catch
                {
                    using var fb = new SolidBrush(dark ? Color.FromArgb(30, 31, 36) : Color.FromArgb(230, 231, 236));
                    g.FillRectangle(fb, bounds);
                }
                finally
                {
                    g.InterpolationMode = prev;
                }
            }
            else
            {
                using var fb = new SolidBrush(dark ? Color.FromArgb(30, 31, 36) : Color.FromArgb(230, 231, 236));
                g.FillRectangle(fb, bounds);
            }

            int a = Math.Max(0, Math.Min(255, (int)Math.Round(tintAlpha * 255f)));
            if (a > 0)
            {
                using var overlay = new SolidBrush(Color.FromArgb(a, tint));
                g.FillRectangle(overlay, bounds);
            }

            // 顶部高光 / 底部压暗，增强“玻璃层次”。
            // 渐变基准用整客户区 fullBounds，跨面板连续；浅色模式底部压暗收敛到 12，避免白色图标彻底看不见。
            using (var hi = new LinearGradientBrush(fullBounds,
                Color.FromArgb(dark ? 46 : 90, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                g.FillRectangle(hi, bounds);

            using (var lo = new LinearGradientBrush(fullBounds,
                Color.FromArgb(0, 0, 0, 0),
                Color.FromArgb(dark ? 70 : 12, 0, 0, 0), LinearGradientMode.Vertical))
                g.FillRectangle(lo, bounds);
        }

        /// <summary>
        /// 临时设置窗口捕获排除：exclude=true 仅用于抓图瞬间，抓完必须传 false 恢复，
        /// 保证外部截图/录屏始终能捕获本窗口。返回是否设置成功。
        /// </summary>
        private bool ApplyCaptureExclusion(bool exclude)
        {
            if (!_liveCaptureSupported || !_form.IsHandleCreated) return false;
            try
            {
                uint flag = exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE;
                return SetWindowDisplayAffinity(_form.Handle, flag);
            }
            catch { return false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Disable();
            _timer.Dispose();
            Bitmap old;
            lock (_backdropLock)
            {
                old = _backdrop;
                _backdrop = null;
            }
            old?.Dispose();
        }
    }
}
