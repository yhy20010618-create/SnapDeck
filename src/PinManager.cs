using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TableClipImg
{
    public sealed class PinManager : IDisposable
    {
        private readonly List<PinWindowForm> _pins = new List<PinWindowForm>();
        private readonly Action<Bitmap> _onCopyImage;
        private readonly Action<Bitmap, Rectangle> _onRequestOcr;
        private bool _allHidden, _disposed, _closingAll;

        public int ActiveCount { get { return _pins.Count; } }

        public PinManager(Action<Bitmap> onCopyImage, Action<Bitmap, Rectangle> onRequestOcr)
        {
            _onCopyImage = onCopyImage; _onRequestOcr = onRequestOcr;
        }

        public PinWindowForm PinBitmap(Bitmap bmp, Point? initialPos = null)
        {
            if (bmp == null || _disposed || _closingAll) return null;
            if (_allHidden) { _allHidden = false; foreach (PinWindowForm p in _pins.ToArray()) if (!p.IsDisposed) p.Visible = true; }
            var pin = new PinWindowForm(bmp, initialPos, _onCopyImage, _onRequestOcr, CloseAll);
            pin.Disposed += delegate { _pins.Remove(pin); };
            _pins.Add(pin);
            try { pin.Show(); return pin; }
            catch { pin.Dispose(); throw; }
        }

        public bool PinFromClipboard(IntPtr ownerHwnd)
        {
            if (_disposed || _closingAll) return false;
            try { return TryPinFromClipboard(ownerHwnd); }
            catch (Exception ex)
            {
                AppLogger.Log("Pin failed: " + ex.Message);
                AppleHudToast.ShowNear("无法创建贴图，请重试", Cursor.Position);
                return false;
            }
        }

        private bool TryPinFromClipboard(IntPtr ownerHwnd)
        {
            using (Bitmap img = NativeClipboard.TryReadClipboardImage(ownerHwnd))
            {
                if (img != null) { PinBitmap(img, null); return true; }
            }
            string text = NativeClipboard.TryReadClipboardText(ownerHwnd);
            if (!string.IsNullOrWhiteSpace(text))
            {
                float dpi = 1f;
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) if (g.DpiX >= 96f) dpi = g.DpiX / 96f; } catch { }
                using (Bitmap card = PinTextCardRenderer.RenderTextCard(text, AppleTheme.IsDarkMode(), dpi)) { PinBitmap(card, null); return true; }
            }
            AppleHudToast.ShowNear("剪贴板暂无可贴图的图片或文本", Cursor.Position);
            return false;
        }

        public void ToggleAllVisibility()
        {
            if (_disposed || _closingAll || _pins.Count == 0) return;
            _allHidden = !_allHidden;
            foreach (PinWindowForm p in _pins.ToArray()) if (!p.IsDisposed) p.Visible = !_allHidden;
            AppleHudToast.ShowNear(_allHidden ? "已隐藏全部贴图" : "已恢复全部贴图", Cursor.Position);
        }

        public void CloseAll()
        {
            if (_closingAll) return;
            _closingAll = true;
            try
            {
                foreach (PinWindowForm p in _pins.ToArray())
                {
                    try { if (!p.IsDisposed) p.Close(); }
                    catch (Exception ex) { AppLogger.Log("Close pin failed: " + ex.Message); }
                    finally { if (!p.IsDisposed) p.Dispose(); }
                }
                _allHidden = false;
            }
            finally { _closingAll = false; }
        }

        public void Dispose() { _disposed = true; CloseAll(); }
    }
}
