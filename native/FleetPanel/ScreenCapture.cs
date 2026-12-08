using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FleetPanel
{
    /// <summary>Reuses a downscaled screen buffer. All pixels stay in memory.</summary>
    internal sealed class ScreenCapture : IDisposable
    {
        // One ninth of the screen pixels is sufficient under the glass blur.
        private const int Downscale = 3;
        private IntPtr memoryDc, dib, bits;
        private int width, height;
        private long signature;
        private bool fresh;

        public WriteableBitmap Bitmap { get; private set; }

        public void Prepare(int sw, int sh, int stretchMode)
        {
            var w = Math.Max(1, sw / Downscale);
            var h = Math.Max(1, sh / Downscale);
            if (w == width && h == height && memoryDc != IntPtr.Zero) return;

            Dispose();
            var header = new Native.BITMAPINFOHEADER
            {
                biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32,
            };
            var screen = Native.GetDC(IntPtr.Zero);
            try
            {
                memoryDc = Native.CreateCompatibleDC(screen);
                dib = Native.CreateDIBSection(screen, ref header, 0, out bits, IntPtr.Zero, 0);
                Native.SelectObject(memoryDc, dib);
                Native.SetStretchBltMode(memoryDc, stretchMode);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
            width = w;
            height = h;
            fresh = true;
        }

        public bool Copy(int left, int top, int sw, int sh)
        {
            var screen = Native.GetDC(IntPtr.Zero);
            try
            {
                return Native.StretchBlt(memoryDc, 0, 0, width, height, screen, left, top, sw, sh, Native.SRCCOPY);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public bool Capture(int left, int top, int sw, int sh)
        {
            if (sw <= 0 || sh <= 0) return false;
            Prepare(sw, sh, Native.HALFTONE);
            if (!Copy(left, top, sw, sh)) return false;
            var current = Fingerprint();
            if (current == signature && !fresh) return false;
            // The screen has no meaningful alpha. Keep the glass frame opaque.
            if (fresh) Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            Bitmap.WritePixels(new Int32Rect(0, 0, width, height), bits, width * height * 4, width * 4);
            fresh = false;
            signature = current;
            return true;
        }

        public void Read(ref byte[] frame, out int w, out int h)
        {
            w = width;
            h = height;
            var size = w * h * 4;
            if (frame == null || frame.Length != size) frame = new byte[size];
            Marshal.Copy(bits, frame, 0, size);
        }

        public long Fingerprint()
        {
            long hash = 1469598103934665603;
            for (var y = 1; y < height; y += Math.Max(1, height / 96))
            {
                for (var x = 1; x < width; x += Math.Max(1, width / 64))
                    hash = (hash ^ Marshal.ReadInt32(bits, (y * width + x) * 4)) * 1099511628211;
            }
            return hash;
        }

        public void Dispose()
        {
            // Release the DC's selection before deleting its bitmap.
            if (memoryDc != IntPtr.Zero) { Native.DeleteDC(memoryDc); memoryDc = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { Native.DeleteObject(dib); dib = IntPtr.Zero; }
        }
    }
}