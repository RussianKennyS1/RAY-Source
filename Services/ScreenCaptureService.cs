
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RAY.Services;

public sealed class ScreenCaptureService
{
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint DIB_RGB_COLORS = 0;

    private const int BI_RGB = 0;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    public sealed record MonitorInfo(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary)
    {
        public IntPtr Handle { get; init; }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();

        int index = 0;

        MonitorEnumProc callback = (handle, dc, rect, data) =>
        {
            var info = new NativeMonitorInfo
            {
                Size = Marshal.SizeOf<NativeMonitorInfo>()
            };

            if (GetMonitorInfo(handle, ref info))
            {
                int width = info.Monitor.Right - info.Monitor.Left;
                int height = info.Monitor.Bottom - info.Monitor.Top;

                monitors.Add(new MonitorInfo(
     index++,
     info.Monitor.Left,
     info.Monitor.Top,
     width,
     height,
     (info.Flags & 1) != 0)
                {
                    Handle = handle
                });
            }

            return true;
        };

        if (!EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            callback,
            IntPtr.Zero))
        {
            throw new InvalidOperationException(
                "Не удалось получить список мониторов.");
        }

        return monitors;
    }

    public BitmapSource CaptureDesktop()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);

        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        return CaptureRegion(x, y, width, height);
    }

    public BitmapSource CaptureMonitor(int monitorIndex)
    {
        var monitors = GetMonitors();

        if (monitorIndex < 0 || monitorIndex >= monitors.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(monitorIndex),
                "Монитор с указанным индексом не найден.");
        }

        var monitor = monitors[monitorIndex];

        return CaptureRegion(
            monitor.X,
            monitor.Y,
            monitor.Width,
            monitor.Height);
    }

    public byte[] CaptureDesktopAsPng()
    {
        return EncodePng(CaptureDesktop());
    }

    public byte[] CaptureMonitorAsPng(int monitorIndex)
    {
        return EncodePng(CaptureMonitor(monitorIndex));
    }

    public byte[] CaptureRegionAsPng(int x, int y, int width, int height)
    {
        return EncodePng(CaptureRegion(x, y, width, height));
    }

    public byte[] CaptureDesktopAsJpeg(int quality = 85)
    {
        return EncodeJpeg(CaptureDesktop(), quality);
    }

    public byte[] CaptureMonitorAsJpeg(
        int monitorIndex,
        int quality = 85)
    {
        return EncodeJpeg(CaptureMonitor(monitorIndex), quality);
    }

    public void SaveDesktopAsPng(string filePath)
    {
        File.WriteAllBytes(filePath, CaptureDesktopAsPng());
    }

    public void SaveMonitorAsPng(
        int monitorIndex,
        string filePath)
    {
        File.WriteAllBytes(
            filePath,
            CaptureMonitorAsPng(monitorIndex));
    }

    private static BitmapSource CaptureRegion(
        int x,
        int y,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException(
                "Некорректный размер области захвата экрана.");
        }

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memoryDc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr pixelBuffer = IntPtr.Zero;

        try
        {
            screenDc = GetDC(IntPtr.Zero);

            if (screenDc == IntPtr.Zero)
                throw new InvalidOperationException(
                    "Не удалось получить контекст рабочего стола.");

            memoryDc = CreateCompatibleDC(screenDc);

            if (memoryDc == IntPtr.Zero)
                throw new InvalidOperationException(
                    "Не удалось создать контекст изображения.");

            bitmap = CreateCompatibleBitmap(
                screenDc,
                width,
                height);

            if (bitmap == IntPtr.Zero)
                throw new InvalidOperationException(
                    "Не удалось создать изображение.");

            oldBitmap = SelectObject(memoryDc, bitmap);

            if (oldBitmap == IntPtr.Zero ||
                oldBitmap == new IntPtr(-1))
            {
                throw new InvalidOperationException(
                    "Не удалось подготовить изображение.");
            }

            bool copied = BitBlt(
                memoryDc,
                0,
                0,
                width,
                height,
                screenDc,
                x,
                y,
                SRCCOPY | CAPTUREBLT);

            if (!copied)
                throw new InvalidOperationException(
                    "Не удалось захватить изображение экрана.");

            SelectObject(memoryDc, oldBitmap);
            oldBitmap = IntPtr.Zero;

            var bitmapInfo = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BI_RGB,
                    SizeImage = (uint)(width * height * 4)
                }
            };

            int bufferSize = checked(width * height * 4);

            pixelBuffer = Marshal.AllocHGlobal(bufferSize);

            int lines = GetDIBits(
                screenDc,
                bitmap,
                0,
                (uint)height,
                pixelBuffer,
                ref bitmapInfo,
                DIB_RGB_COLORS);

            if (lines != height)
            {
                throw new InvalidOperationException(
                    "Не удалось прочитать пиксели экрана.");
            }

            byte[] pixels = new byte[bufferSize];

            Marshal.Copy(
                pixelBuffer,
                pixels,
                0,
                bufferSize);

            BitmapSource result = BitmapSource.Create(
                width,
                height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                pixels,
                width * 4);

            result.Freeze();

            return result;
        }
        finally
        {
            if (pixelBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(pixelBuffer);

            if (oldBitmap != IntPtr.Zero &&
                oldBitmap != new IntPtr(-1))
            {
                SelectObject(memoryDc, oldBitmap);
            }

            if (bitmap != IntPtr.Zero)
                DeleteObject(bitmap);

            if (memoryDc != IntPtr.Zero)
                DeleteDC(memoryDc);

            if (screenDc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using var stream = new MemoryStream();
        encoder.Save(stream);

        return stream.ToArray();
    }

    private static byte[] EncodeJpeg(
        BitmapSource image,
        int quality)
    {
        quality = Math.Clamp(quality, 1, 100);

        var encoder = new JpegBitmapEncoder
        {
            QualityLevel = quality
        };

        encoder.Frames.Add(BitmapFrame.Create(image));

        using var stream = new MemoryStream();
        encoder.Save(stream);

        return stream.ToArray();
    }

    private delegate bool MonitorEnumProc(
        IntPtr monitor,
        IntPtr dc,
        IntPtr rect,
        IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(
        IntPtr hwnd,
        IntPtr dc);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(
        IntPtr dc,
        IntPtr clip,
        MonitorEnumProc callback,
        IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref NativeMonitorInfo info);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(
        IntPtr dc,
        int width,
        int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(
        IntPtr dc,
        IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr destinationDc,
        int destinationX,
        int destinationY,
        int width,
        int height,
        IntPtr sourceDc,
        int sourceX,
        int sourceY,
        uint operation);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr dc,
        IntPtr bitmap,
        uint startScan,
        uint scanLines,
        IntPtr bits,
        ref BitmapInfo info,
        uint usage);
}
