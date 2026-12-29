using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace TableClipImg
{
    /// <summary>
    /// High-performance screen snapshot holding native 32bpp top-down DIBSection surfaces
    /// (BrightMemDc &amp; DimmedMemDc) for zero-overdraw BitBlt plus flat RawBgra for O(1) color sampling.
    /// </summary>
    public sealed class ScreenSnapshot : IDisposable
    {
        private static readonly byte[] DimLut = BuildDimLut();

        public Rectangle VirtualBounds;
        private Bitmap _image;
        public Bitmap Image
        {
            get
            {
                if (_image == null && _brightBitsPtr != IntPtr.Zero && PixelWidth > 0 && PixelHeight > 0)
                    _image = new Bitmap(PixelWidth, PixelHeight, RawStride, PixelFormat.Format32bppPArgb, _brightBitsPtr);
                else if (_image == null && RawBgra != null && PixelWidth > 0 && PixelHeight > 0)
                    _image = CreatePArgbBitmapFromBgra(RawBgra, PixelWidth, PixelHeight);
                return _image;
            }
            set { _image = value; }
        }
        public Bitmap DimmedImage;
        public byte[] RawBgra;
        public int PixelWidth, PixelHeight, RawStride;

        private IntPtr _brightMemDc, _brightDib, _brightOldObj, _brightBitsPtr;
        private IntPtr _dimmedMemDc, _dimmedDib, _dimmedOldObj, _dimmedBitsPtr;

        public bool HasNativeBlitSurfaces { get { return _brightMemDc != IntPtr.Zero && _dimmedMemDc != IntPtr.Zero; } }

        private static byte[] BuildDimLut()
        {
            byte[] lut = new byte[256];
            for (int i = 0; i < 256; i++) lut[i] = (byte)((i * 143 + 128) >> 8);
            return lut;
        }

        private static bool AllocateDibSurface(int w, int h, out IntPtr memDc, out IntPtr hDib, out IntPtr oldObj, out IntPtr bitsPtr)
        {
            memDc = hDib = oldObj = bitsPtr = IntPtr.Zero;
            memDc = Win32Native.CreateCompatibleDC(IntPtr.Zero);
            if (memDc == IntPtr.Zero) return false;

            var bmi = new Win32Native.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = Win32Native.BI_RGB;
            bmi.bmiHeader.biSizeImage = (uint)(w * h * 4);

            hDib = Win32Native.CreateDIBSection(memDc, ref bmi, Win32Native.DIB_RGB_COLORS, out bitsPtr, IntPtr.Zero, 0);
            if (hDib != IntPtr.Zero && bitsPtr != IntPtr.Zero)
            {
                oldObj = Win32Native.SelectObject(memDc, hDib);
                if (oldObj != IntPtr.Zero) return true;
            }
            ReleaseSurface(ref memDc, ref hDib, ref oldObj, ref bitsPtr);
            return false;
        }

        public bool BitBltSceneZeroOverdraw(IntPtr dstHdc, Rectangle dirty, Rectangle activeRect)
        {
            if (dstHdc == IntPtr.Zero || _dimmedMemDc == IntPtr.Zero || _brightMemDc == IntPtr.Zero) return false;
            if (dirty.Width <= 0 || dirty.Height <= 0) return true;

            Rectangle bright = (activeRect.Width > 0 && activeRect.Height > 0) ? Rectangle.Intersect(activeRect, dirty) : Rectangle.Empty;
            if (bright.Width <= 0 || bright.Height <= 0)
            {
                Win32Native.BitBlt(dstHdc, dirty.X, dirty.Y, dirty.Width, dirty.Height, _dimmedMemDc, dirty.X, dirty.Y, Win32Native.SRCCOPY);
                return true;
            }
            int topH = bright.Top - dirty.Top;
            if (topH > 0) Win32Native.BitBlt(dstHdc, dirty.Left, dirty.Top, dirty.Width, topH, _dimmedMemDc, dirty.Left, dirty.Top, Win32Native.SRCCOPY);
            int botH = dirty.Bottom - bright.Bottom;
            if (botH > 0) Win32Native.BitBlt(dstHdc, dirty.Left, bright.Bottom, dirty.Width, botH, _dimmedMemDc, dirty.Left, bright.Bottom, Win32Native.SRCCOPY);
            int leftW = bright.Left - dirty.Left;
            if (leftW > 0) Win32Native.BitBlt(dstHdc, dirty.Left, bright.Top, leftW, bright.Height, _dimmedMemDc, dirty.Left, bright.Top, Win32Native.SRCCOPY);
            int rightW = dirty.Right - bright.Right;
            if (rightW > 0) Win32Native.BitBlt(dstHdc, bright.Right, bright.Top, rightW, bright.Height, _dimmedMemDc, bright.Right, bright.Top, Win32Native.SRCCOPY);
            Win32Native.BitBlt(dstHdc, bright.Left, bright.Top, bright.Width, bright.Height, _brightMemDc, bright.Left, bright.Top, Win32Native.SRCCOPY);
            return true;
        }

        public Bitmap CropFromRawBgra(Rectangle region)
        {
            if (RawBgra == null || PixelWidth <= 0 || PixelHeight <= 0) return null;
            Rectangle safe = Rectangle.Intersect(region, new Rectangle(0, 0, PixelWidth, PixelHeight));
            if (safe.Width <= 0 || safe.Height <= 0) return null;
            Bitmap crop = new Bitmap(safe.Width, safe.Height, PixelFormat.Format32bppPArgb);
            BitmapData bd = crop.LockBits(new Rectangle(0, 0, safe.Width, safe.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = safe.Width * 4, srcXOff = safe.X * 4;
                if (rowBytes == RawStride && rowBytes == bd.Stride)
                    Marshal.Copy(RawBgra, safe.Y * RawStride, bd.Scan0, rowBytes * safe.Height);
                else for (int y = 0; y < safe.Height; y++)
                    Marshal.Copy(RawBgra, (safe.Y + y) * RawStride + srcXOff, IntPtr.Add(bd.Scan0, y * bd.Stride), rowBytes);
            }
            finally { crop.UnlockBits(bd); }
            return crop;
        }

        public static ScreenSnapshot FromRawBgra(Rectangle virtualBounds, int width, int height, byte[] rawBgra)
        {
            if (width <= 0 || height <= 0 || rawBgra == null || (long)width * height > rawBgra.Length / 4)
                throw new ArgumentException("Invalid BGRA dimensions or buffer length.", "rawBgra");
            ScreenSnapshot snap = new ScreenSnapshot { VirtualBounds = virtualBounds, PixelWidth = width, PixelHeight = height, RawStride = width * 4, RawBgra = rawBgra };
            try { snap.PopulateSurfacesFromRawBgra(rawBgra, width, height); return snap; }
            catch { snap.Dispose(); throw; }
        }

        public void EnsureFastBuffers()
        {
            if ((HasNativeBlitSurfaces && RawBgra != null && PixelWidth > 0 && PixelHeight > 0) || _image == null) return;
            int w = _image.Width, h = _image.Height, stride = w * 4;
            byte[] raw = new byte[stride * h];
            BitmapData src = _image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                if (src.Stride == stride) Marshal.Copy(src.Scan0, raw, 0, raw.Length);
                else for (int y = 0; y < h; y++) Marshal.Copy(IntPtr.Add(src.Scan0, y * src.Stride), raw, y * stride, stride);
            }
            finally { _image.UnlockBits(src); }
            if (DimmedImage != null) { DimmedImage.Dispose(); DimmedImage = null; }
            _image.Dispose(); _image = null;
            RawBgra = raw; PixelWidth = w; PixelHeight = h; RawStride = stride;
            PopulateSurfacesFromRawBgra(raw, w, h);
        }

        private void PopulateSurfacesFromRawBgra(byte[] rawBgra, int width, int height)
        {
            int stride = width * 4, totalBytes = stride * height;
            byte[] dimBgra = new byte[totalBytes], lut = DimLut;
            Action<int, int> dimRange = delegate(int idx, int end)
            {
                while (idx < end)
                {
                    dimBgra[idx] = lut[rawBgra[idx]];
                    dimBgra[idx + 1] = lut[rawBgra[idx + 1]];
                    dimBgra[idx + 2] = lut[rawBgra[idx + 2]];
                    rawBgra[idx + 3] = dimBgra[idx + 3] = 255;
                    idx += 4;
                }
            };
            if ((long)width * height >= 262144)
            {
                int chunkRows = Math.Max(32, height / Math.Max(2, Environment.ProcessorCount * 2));
                Parallel.For(0, (height + chunkRows - 1) / chunkRows, delegate(int c)
                {
                    int ys = c * chunkRows, ye = Math.Min(height, ys + chunkRows);
                    dimRange(ys * stride, ye * stride);
                });
            }
            else dimRange(0, totalBytes);

            ReleaseNativeSurfaces();
            if (AllocateDibSurface(width, height, out _brightMemDc, out _brightDib, out _brightOldObj, out _brightBitsPtr) &&
                AllocateDibSurface(width, height, out _dimmedMemDc, out _dimmedDib, out _dimmedOldObj, out _dimmedBitsPtr))
            {
                Marshal.Copy(rawBgra, 0, _brightBitsPtr, totalBytes);
                Marshal.Copy(dimBgra, 0, _dimmedBitsPtr, totalBytes);
                Win32Native.GdiFlush();
            }
            else
            {
                ReleaseNativeSurfaces();
                _image = CreatePArgbBitmapFromBgra(rawBgra, width, height);
                DimmedImage = CreatePArgbBitmapFromBgra(dimBgra, width, height);
            }
        }

        private static void ReleaseSurface(ref IntPtr dc, ref IntPtr dib, ref IntPtr oldObj, ref IntPtr bits)
        {
            if (oldObj != IntPtr.Zero && dc != IntPtr.Zero) { Win32Native.SelectObject(dc, oldObj); oldObj = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { Win32Native.DeleteObject(dib); dib = IntPtr.Zero; }
            if (dc != IntPtr.Zero) { Win32Native.DeleteDC(dc); dc = IntPtr.Zero; }
            bits = IntPtr.Zero;
        }

        private void ReleaseNativeSurfaces()
        {
            ReleaseSurface(ref _brightMemDc, ref _brightDib, ref _brightOldObj, ref _brightBitsPtr);
            ReleaseSurface(ref _dimmedMemDc, ref _dimmedDib, ref _dimmedOldObj, ref _dimmedBitsPtr);
        }

        internal static Bitmap CreatePArgbBitmapFromBgra(byte[] bgra, int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = width * 4;
                if (bd.Stride == stride) Marshal.Copy(bgra, 0, bd.Scan0, checked(stride * height));
                else for (int y = 0; y < height; y++) Marshal.Copy(bgra, y * stride, IntPtr.Add(bd.Scan0, y * bd.Stride), stride);
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        public Color GetPixelFast(int x, int y)
        {
            if (RawBgra != null && PixelWidth > 0 && PixelHeight > 0)
            {
                int cx = x < 0 ? 0 : (x >= PixelWidth ? PixelWidth - 1 : x);
                int cy = y < 0 ? 0 : (y >= PixelHeight ? PixelHeight - 1 : y);
                int idx = cy * RawStride + (cx << 2);
                return Color.FromArgb(255, RawBgra[idx + 2], RawBgra[idx + 1], RawBgra[idx]);
            }
            return Image != null ? Image.GetPixel(Math.Max(0, Math.Min(Image.Width - 1, x)), Math.Max(0, Math.Min(Image.Height - 1, y))) : Color.Black;
        }

        public void CopyNeighborhoodBgra(int centerX, int centerY, int gridN, byte[] dstBgra)
        {
            int half = gridN >> 1, dstIdx = 0;
            byte[] src = RawBgra;
            if (src == null || PixelWidth <= 0 || PixelHeight <= 0) { Array.Clear(dstBgra, 0, dstBgra.Length); return; }

            for (int dy = -half; dy <= half; dy++)
            {
                int sy = centerY + dy;
                int startX = centerX - half;
                if (sy >= 0 && sy < PixelHeight && startX >= 0 && startX + gridN <= PixelWidth)
                {
                    Buffer.BlockCopy(src, sy * RawStride + (startX << 2), dstBgra, dstIdx, gridN << 2);
                    dstIdx += gridN << 2;
                    continue;
                }
                for (int dx = 0; dx < gridN; dx++)
                {
                    int sx = startX + dx;
                    if (sy >= 0 && sy < PixelHeight && sx >= 0 && sx < PixelWidth)
                    {
                        int sIdx = sy * RawStride + (sx << 2);
                        dstBgra[dstIdx] = src[sIdx]; dstBgra[dstIdx + 1] = src[sIdx + 1]; dstBgra[dstIdx + 2] = src[sIdx + 2];
                    }
                    else { dstBgra[dstIdx] = dstBgra[dstIdx + 1] = dstBgra[dstIdx + 2] = 0; }
                    dstBgra[dstIdx + 3] = 255;
                    dstIdx += 4;
                }
            }
        }

        public void Dispose()
        {
            if (_image != null) { _image.Dispose(); _image = null; }
            if (DimmedImage != null) { DimmedImage.Dispose(); DimmedImage = null; }
            ReleaseNativeSurfaces();
            RawBgra = null;
        }
    }

    public static class ScreenCaptureHelper
    {
        private const int CAPTUREBLT = 0x40000000;
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref Win32Native.BITMAPINFO lpbi, uint uUsage);

        private static byte[] CaptureRegionRawBgra(Rectangle screenRect, out int w, out int h)
        {
            w = Math.Max(1, screenRect.Width);
            h = Math.Max(1, screenRect.Height);
            if ((long)w * h > int.MaxValue / 4) return null;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            IntPtr memDc = IntPtr.Zero, hBitmap = IntPtr.Zero, oldObj = IntPtr.Zero;
            try
            {
                memDc = Win32Native.CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero) return null;
                hBitmap = CreateCompatibleBitmap(screenDc, w, h);
                if (hBitmap == IntPtr.Zero) return null;
                oldObj = Win32Native.SelectObject(memDc, hBitmap);
                if (oldObj == IntPtr.Zero) return null;
                if (!Win32Native.BitBlt(memDc, 0, 0, w, h, screenDc, screenRect.X, screenRect.Y, Win32Native.SRCCOPY | CAPTUREBLT))
                    return null;
                if (Win32Native.SelectObject(memDc, oldObj) == IntPtr.Zero) return null;
                oldObj = IntPtr.Zero;

                var bmi = new Win32Native.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = w; bmi.bmiHeader.biHeight = -h;
                bmi.bmiHeader.biPlanes = 1; bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = Win32Native.BI_RGB;
                bmi.bmiHeader.biSizeImage = (uint)(w * h * 4);

                byte[] rawBgra = new byte[w * h * 4];
                return GetDIBits(memDc, hBitmap, 0, (uint)h, rawBgra, ref bmi, Win32Native.DIB_RGB_COLORS) == h ? rawBgra : null;
            }
            finally
            {
                if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) Win32Native.SelectObject(memDc, oldObj);
                if (hBitmap != IntPtr.Zero) Win32Native.DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) Win32Native.DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public static ScreenSnapshot CaptureVirtualScreen()
        {
            Rectangle vb = SystemInformation.VirtualScreen;
            int w, h;
            byte[] rawBgra = CaptureRegionRawBgra(vb, out w, out h);
            if (rawBgra == null) rawBgra = CaptureRegionRawBgra(vb, out w, out h);
            if (rawBgra == null) throw new InvalidOperationException("未能完整读取屏幕，请重试截图。");
            return ScreenSnapshot.FromRawBgra(vb, w, h, rawBgra);
        }

        public static Bitmap CaptureScreenRegion(Rectangle screenRect)
        {
            int w, h;
            byte[] rawBgra = CaptureRegionRawBgra(screenRect, out w, out h);
            if (rawBgra != null)
            {
                for (int i = 3; i < rawBgra.Length; i += 4) rawBgra[i] = 255;
                return ScreenSnapshot.CreatePArgbBitmapFromBgra(rawBgra, w, h);
            }
            return null; // Never pass an invented blank frame to the stitcher.
        }
    }

    public sealed class DetectedWindowInfo { public IntPtr Hwnd; public Rectangle Bounds; public string ClassName; }

    public sealed class WindowDetector : IDisposable
    {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14, GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080;
        private const uint CWP_SKIP_ALL = 0x0007;
        private const int MaxUiaDrillDepth = 6, MaxUiaSiblingsPerLevel = 120, UiaTimeBudgetMs = 60;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern IntPtr ChildWindowFromPointEx(IntPtr hwndParent, POINT pt, uint uFlags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        private readonly List<DetectedWindowInfo> _topWindows = new List<DetectedWindowInfo>();
        private readonly Dictionary<IntPtr, AutomationElement> _uiaRootCache = new Dictionary<IntPtr, AutomationElement>();
        private readonly Rectangle _virtualBounds;
        private readonly uint _ownPid;
        private readonly object _uiaLock = new object();
        private IntPtr _uiaResultHwnd;
        private Point _lastUiaQueryPt = new Point(int.MinValue, int.MinValue), _uiaResultPt = new Point(int.MinValue, int.MinValue);
        private List<Rectangle> _uiaResultRects;
        private long _lastUiaDispatchMs = -80, _lastCandQueryMs = -100;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private volatile bool _uiaBusy, _disposed;
        private DetectedWindowInfo _lastHitWindow;
        private List<Rectangle> _lastCandResult;
        private Rectangle _lastMonitorBounds;

        public event Action UiaCandidatesUpdated;
        public IList<DetectedWindowInfo> TopWindows { get { return _topWindows; } }

        public WindowDetector(Rectangle virtualBounds)
        {
            _virtualBounds = virtualBounds;
            _ownPid = (uint)Process.GetCurrentProcess().Id;
            SnapshotTopLevelWindows();
        }

        private void SnapshotTopLevelWindows()
        {
            _topWindows.Clear();
            EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                uint pid;
                Win32Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == _ownPid) return true;
                int cloaked;
                try { if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0) return true; } catch { }

                StringBuilder clsSb = new StringBuilder(64);
                GetClassName(hwnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "EdgeUiInputTopWndClass") return true;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & WS_EX_TRANSPARENT) != 0 && (ex & WS_EX_TOOLWINDOW) != 0) return true;

                Rectangle clipped = Rectangle.Intersect(GetAccurateWindowBounds(hwnd), _virtualBounds);
                if (clipped.Width >= 20 && clipped.Height >= 20)
                    _topWindows.Add(new DetectedWindowInfo { Hwnd = hwnd, Bounds = clipped, ClassName = cls });
                return true;
            }, IntPtr.Zero);
        }

        private static Rectangle GetAccurateWindowBounds(IntPtr hwnd)
        {
            RECT r;
            try
            {
                if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0 && r.Right > r.Left && r.Bottom > r.Top)
                    return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            }
            catch { }
            return GetWindowRect(hwnd, out r) ? new Rectangle(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top)) : Rectangle.Empty;
        }

        public List<Rectangle> GetCandidatesAt(Point screenPt, bool bypassThrottle = false)
        {
            long nowMs = _sw.ElapsedMilliseconds;
            DetectedWindowInfo hitWin = null;
            for (int i = 0; i < _topWindows.Count; i++)
                if (_topWindows[i].Bounds.Contains(screenPt)) { hitWin = _topWindows[i]; break; }

            if (!bypassThrottle && _lastCandResult != null && _lastCandResult.Count > 0 &&
                ReferenceEquals(hitWin, _lastHitWindow) && (nowMs - _lastCandQueryMs) < 20 &&
                _lastMonitorBounds.Contains(screenPt) && _lastCandResult[0].Contains(screenPt))
                return _lastCandResult;

            List<Rectangle> list = new List<Rectangle>(8);
            if (hitWin != null)
            {
                lock (_uiaLock)
                {
                    if (_uiaResultRects != null && _uiaResultHwnd == hitWin.Hwnd &&
                        Math.Abs(screenPt.X - _uiaResultPt.X) <= 18 && Math.Abs(screenPt.Y - _uiaResultPt.Y) <= 18)
                    {
                        for (int i = 0; i < _uiaResultRects.Count; i++)
                            if (_uiaResultRects[i].Contains(screenPt)) AddDistinctRect(list, _uiaResultRects[i]);
                    }
                }
                List<Rectangle> childRects = WalkWin32Children(hitWin.Hwnd, screenPt, hitWin.Bounds);
                for (int i = childRects.Count - 1; i >= 0; i--) AddDistinctRect(list, childRects[i]);
                AddDistinctRect(list, hitWin.Bounds);
                ScheduleAsyncUia(hitWin.Hwnd, hitWin.Bounds, screenPt);
            }

            Screen scr = Screen.FromPoint(screenPt);
            _lastMonitorBounds = scr != null ? Rectangle.Intersect(scr.Bounds, _virtualBounds) : _virtualBounds;
            AddDistinctRect(list, _lastMonitorBounds);
            list.Sort(delegate(Rectangle a, Rectangle b) { return ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height); });
            _lastCandQueryMs = nowMs; _lastHitWindow = hitWin; _lastCandResult = list;
            return list;
        }

        private List<Rectangle> WalkWin32Children(IntPtr topHwnd, Point screenPt, Rectangle clipBounds)
        {
            List<Rectangle> chain = new List<Rectangle>(4);
            IntPtr cur = topHwnd;
            for (int depth = 0; depth < 6; depth++)
            {
                POINT pt = new POINT { X = screenPt.X, Y = screenPt.Y };
                if (!ScreenToClient(cur, ref pt)) break;
                IntPtr child = ChildWindowFromPointEx(cur, pt, CWP_SKIP_ALL);
                if (child == IntPtr.Zero || child == cur) break;
                RECT rc;
                if (GetWindowRect(child, out rc))
                {
                    Rectangle r = Rectangle.Intersect(new Rectangle(rc.Left, rc.Top, Math.Max(0, rc.Right - rc.Left), Math.Max(0, rc.Bottom - rc.Top)), clipBounds);
                    if (r.Width >= 16 && r.Height >= 16 && r.Contains(screenPt)) chain.Add(r);
                }
                cur = child;
            }
            return chain;
        }

        private void ScheduleAsyncUia(IntPtr topHwnd, Rectangle windowBounds, Point screenPt)
        {
            if (_disposed || _uiaBusy || topHwnd == IntPtr.Zero) return;
            long now = _sw.ElapsedMilliseconds;
            if (now - _lastUiaDispatchMs < 80) return;
            if (_uiaResultHwnd == topHwnd && Math.Abs((long)screenPt.X - _lastUiaQueryPt.X) < 6 &&
                Math.Abs((long)screenPt.Y - _lastUiaQueryPt.Y) < 6) return;

            _lastUiaDispatchMs = now; _lastUiaQueryPt = screenPt; _uiaBusy = true;
            Rectangle clip = Rectangle.Intersect(windowBounds, _virtualBounds);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (_disposed) return;
                    long ms;
                    List<Rectangle> rects = QueryUiaFromHandleTopDown(topHwnd, clip, screenPt, UiaTimeBudgetMs, out ms);
                    if (!_disposed && rects != null && rects.Count > 0)
                    {
                        lock (_uiaLock) { _uiaResultHwnd = topHwnd; _uiaResultPt = screenPt; _uiaResultRects = rects; }
                        Action cb = UiaCandidatesUpdated;
                        if (cb != null) cb();
                    }
                }
                catch { }
                finally { _uiaBusy = false; }
            });
        }

        public List<Rectangle> QueryUiaFromHandleTopDown(IntPtr topHwnd, Rectangle clipBounds, Point screenPt, int budgetMs, out long elapsedMs)
        {
            Stopwatch budget = Stopwatch.StartNew();
            List<Rectangle> found = new List<Rectangle>(8);
            elapsedMs = 0;
            if (topHwnd == IntPtr.Zero || _disposed) return found;
            try
            {
                AutomationElement current = GetOrCreateCachedRootElement(topHwnd);
                TreeWalker walker = TreeWalker.ControlViewWalker;
                for (int depth = 0; depth < MaxUiaDrillDepth && current != null && !_disposed && budget.ElapsedMilliseconds < budgetMs; depth++)
                {
                    AutomationElement bestChild = null, child = null;
                    long bestArea = long.MaxValue;
                    try { child = walker.GetFirstChild(current); } catch { break; }
                    for (int scanned = 0; child != null && !_disposed && scanned < MaxUiaSiblingsPerLevel && budget.ElapsedMilliseconds < budgetMs; scanned++)
                    {
                        try
                        {
                            System.Windows.Rect wr = child.Current.BoundingRectangle;
                            if (!wr.IsEmpty && !double.IsInfinity(wr.Width) && !double.IsInfinity(wr.Height) &&
                                wr.Width >= 14 && wr.Height >= 14 &&
                                screenPt.X >= wr.Left && screenPt.X <= wr.Right && screenPt.Y >= wr.Top && screenPt.Y <= wr.Bottom)
                            {
                                Rectangle r = new Rectangle((int)Math.Round(wr.Left), (int)Math.Round(wr.Top), (int)Math.Round(wr.Width), (int)Math.Round(wr.Height));
                                if (!clipBounds.IsEmpty) r = Rectangle.Intersect(r, clipBounds);
                                if (r.Width >= 14 && r.Height >= 14 && r.Contains(screenPt))
                                {
                                    AddDistinctRect(found, r);
                                    long area = (long)r.Width * r.Height;
                                    if (area < bestArea) { bestArea = area; bestChild = child; }
                                }
                            }
                        }
                        catch { }
                        try { child = walker.GetNextSibling(child); } catch { break; }
                    }
                    if (bestChild == null) break;
                    current = bestChild;
                }
            }
            catch { }
            finally { budget.Stop(); elapsedMs = budget.ElapsedMilliseconds; }
            return found;
        }

        private AutomationElement GetOrCreateCachedRootElement(IntPtr hwnd)
        {
            lock (_uiaLock) { AutomationElement c; if (_uiaRootCache.TryGetValue(hwnd, out c)) return c; }
            AutomationElement created = null;
            try { created = AutomationElement.FromHandle(hwnd); } catch { }
            if (created != null) lock (_uiaLock) { if (!_disposed && _uiaRootCache.Count < 32) _uiaRootCache[hwnd] = created; }
            return created;
        }

        private static void AddDistinctRect(List<Rectangle> list, Rectangle r)
        {
            if (r.Width < 12 || r.Height < 12) return;
            for (int i = 0; i < list.Count; i++)
            {
                Rectangle e = list[i];
                if (Math.Abs(e.X - r.X) <= 3 && Math.Abs(e.Y - r.Y) <= 3 && Math.Abs(e.Width - r.Width) <= 6 && Math.Abs(e.Height - r.Height) <= 6) return;
            }
            list.Add(r);
        }

        public void Dispose() { _disposed = true; lock (_uiaLock) _uiaRootCache.Clear(); }
    }
}
