using System.Runtime.InteropServices;

namespace OsuDaShopee.Game.Platform;

/// <summary>
/// Decodes JPEG (and other Windows-supported image formats like GIF/TIFF/BMP/PNG) in memory via native Windows GDI+
/// and encodes them as a clean uncompressed 24-bit BMP buffer that Raylib's LoadImageFromMemory(".bmp", ...) always reads reliably.
/// </summary>
internal static class WindowsImageDecoder
{
    private const int PixelFormat24bppRgb = 0x00021808;
    private const int ImageLockModeRead = 0x0001;

    private static readonly object InitLock = new();
    private static bool _initialized;
    private static nuint _gdiplusToken;

    public static byte[]? TryDecodeToBmpBytes(byte[] encodedBytes)
    {
        if (encodedBytes is null || encodedBytes.Length < 12)
            return null;

        if (!OperatingSystem.IsWindows())
            return null;

        if (!EnsureInitialized())
            return null;

        nint hGlobal = 0;
        nint pStream = 0;
        nint bitmap = 0;

        try
        {
            hGlobal = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (nuint)encodedBytes.Length);
            if (hGlobal == 0)
                return null;

            nint locked = GlobalLock(hGlobal);
            if (locked == 0)
            {
                GlobalFree(hGlobal);
                hGlobal = 0;
                return null;
            }

            try
            {
                Marshal.Copy(encodedBytes, 0, locked, encodedBytes.Length);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            // fDeleteOnRelease = true transfers ownership of hGlobal to IStream on success
            int hr = CreateStreamOnHGlobal(hGlobal, true, out pStream);
            if (hr != 0 || pStream == 0)
            {
                GlobalFree(hGlobal);
                hGlobal = 0;
                return null;
            }
            hGlobal = 0;

            if (GdipCreateBitmapFromStream(pStream, out bitmap) != 0 || bitmap == 0)
                return null;

            if (GdipGetImageWidth(bitmap, out uint width) != 0 ||
                GdipGetImageHeight(bitmap, out uint height) != 0 ||
                width == 0 || height == 0 || width > 8192 || height > 8192)
            {
                return null;
            }

            var lockRect = new GpRect { X = 0, Y = 0, Width = (int)width, Height = (int)height };
            var data = new BitmapData();
            if (GdipBitmapLockBits(bitmap, ref lockRect, ImageLockModeRead, PixelFormat24bppRgb, ref data) != 0)
                return null;

            try
            {
                int w = (int)width;
                int h = (int)height;
                int dstStride = ((w * 3) + 3) & ~3;
                int pixelBytes = dstStride * h;
                int totalSize = 54 + pixelBytes;
                byte[] bmp = new byte[totalSize];

                // BITMAPFILEHEADER (14 bytes)
                bmp[0] = (byte)'B';
                bmp[1] = (byte)'M';
                WriteInt32(bmp, 2, totalSize);
                WriteInt32(bmp, 10, 54);

                // BITMAPINFOHEADER (40 bytes)
                WriteInt32(bmp, 14, 40);
                WriteInt32(bmp, 18, w);
                WriteInt32(bmp, 22, h); // Positive height = bottom-up rows (universal BMP format)
                WriteInt16(bmp, 26, 1);
                WriteInt16(bmp, 28, 24);
                WriteInt32(bmp, 30, 0); // BI_RGB
                WriteInt32(bmp, 34, pixelBytes);

                int srcStride = data.Stride;
                int copyRowLen = w * 3;
                for (int y = 0; y < h; y++)
                {
                    int srcY = h - 1 - y;
                    nint srcRowPtr = data.Scan0 + srcY * srcStride;
                    Marshal.Copy(srcRowPtr, bmp, 54 + y * dstStride, copyRowLen);
                }

                return bmp;
            }
            finally
            {
                GdipBitmapUnlockBits(bitmap, ref data);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (bitmap != 0)
                GdipDisposeImage(bitmap);
            if (pStream != 0)
                Marshal.Release(pStream);
            if (hGlobal != 0)
                GlobalFree(hGlobal);
        }
    }

    private static bool EnsureInitialized()
    {
        if (_initialized)
            return true;

        lock (InitLock)
        {
            if (_initialized)
                return true;

            try
            {
                var input = new GdiplusStartupInput { GdiplusVersion = 1 };
                if (GdiplusStartup(out _gdiplusToken, ref input, 0) == 0)
                {
                    _initialized = true;
                    return true;
                }
            }
            catch
            {
                // Ignore GDI+ startup errors on unsupported platforms.
            }
            return false;
        }
    }

    private static void WriteInt16(byte[] buf, int offset, short value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteInt32(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        buf[offset + 2] = (byte)((value >> 16) & 0xFF);
        buf[offset + 3] = (byte)((value >> 24) & 0xFF);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public nint DebugEventCallback;
        [MarshalAs(UnmanagedType.Bool)] public bool SuppressBackgroundThread;
        [MarshalAs(UnmanagedType.Bool)] public bool SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpRect
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapData
    {
        public uint Width;
        public uint Height;
        public int Stride;
        public int PixelFormat;
        public nint Scan0;
        public nuint Reserved;
    }

    [DllImport("gdiplus.dll")]
    private static extern int GdiplusStartup(out nuint token, ref GdiplusStartupInput input, nint output);

    [DllImport("gdiplus.dll")]
    private static extern int GdipCreateBitmapFromStream(nint stream, out nint bitmap);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageWidth(nint image, out uint width);

    [DllImport("gdiplus.dll")]
    private static extern int GdipGetImageHeight(nint image, out uint height);

    [DllImport("gdiplus.dll")]
    private static extern int GdipBitmapLockBits(nint bitmap, ref GpRect rect, uint flags, int format, ref BitmapData lockedBitmapData);

    [DllImport("gdiplus.dll")]
    private static extern int GdipBitmapUnlockBits(nint bitmap, ref BitmapData lockedBitmapData);

    [DllImport("gdiplus.dll")]
    private static extern int GdipDisposeImage(nint image);

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(nint hGlobal, [MarshalAs(UnmanagedType.Bool)] bool fDeleteOnRelease, out nint ppstm);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint hMem);
}
