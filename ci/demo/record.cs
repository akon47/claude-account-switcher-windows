#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
// README 의 움직이는 그림을 만드는 도구(record.ps1 이 부른다).
//   capture <프로세스 번호> <폴더> <ms> [간격 ms]   그 프로세스의 가장 큰 창을 일정 간격으로 찍어 PNG 로 둔다(이름에 시작부터의 ms. 바뀌지 않은 화면은 건너뛴다)
//   gif <out.gif> <폴더> [--from ms] [--to ms] [--hold ms] [--max-delay ms]   찍어 둔 화면을 GIF 로(같은 색 256개 · 바뀐 곳만 담는다)
//   gif <out.gif> <목록.txt>                                                   목록의 줄마다 "<png> <ms>" — 따로 찍은 그림을 이어 붙일 때
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

if (args.Length >= 4 && args[0] == "capture") Capture(int.Parse(args[1]), args[2], int.Parse(args[3]), args.Length > 4 ? int.Parse(args[4]) : 100);
else if (args.Length >= 3 && args[0] == "gif") MakeGif(args);
else Console.WriteLine("capture <pid> <dir> <ms> [interval] | gif <out.gif> <dir|list.txt> [--from ms] [--to ms] [--hold ms] [--max-delay ms]");

static void Capture(int pid, string dir, int duration, int interval)
{
    Native.SetProcessDpiAwarenessContext(-4);
    Directory.CreateDirectory(dir);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    int[]? last = null;
    int saved = 0;
    while (clock.ElapsedMilliseconds < duration)
    {
        long at = clock.ElapsedMilliseconds;
        nint hwnd = Largest(pid);
        if (hwnd != 0 && Grab(hwnd) is { } frame && (last is null || !frame.Pixels.AsSpan().SequenceEqual(last)))
        {
            Save(frame.Pixels, frame.Width, frame.Height, Path.Combine(dir, $"{at:000000}.png"));
            last = frame.Pixels;
            saved++;
        }
        else if (hwnd == 0 && saved > 0) break; // 창이 닫혔다
        int rest = interval - (int)(clock.ElapsedMilliseconds - at);
        if (rest > 0) Thread.Sleep(rest);
    }
    Console.WriteLine($"{saved} frames");
}

static nint Largest(int pid)
{
    nint best = 0;
    long area = 0;
    Native.EnumWindows((hwnd, _) =>
    {
        Native.GetWindowThreadProcessId(hwnd, out int owner);
        if (owner != pid || !Native.IsWindowVisible(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return true;
        long size = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
        if (size > area) (best, area) = (hwnd, size);
        return true;
    }, 0);
    return area > 200 * 200 ? best : 0;
}

static unsafe (int[] Pixels, int Width, int Height)? Grab(nint hwnd)
{
    if (!Native.GetWindowRect(hwnd, out var r)) return null;
    int width = r.Right - r.Left, height = r.Bottom - r.Top;
    nint screen = Native.GetDC(0), memory = Native.CreateCompatibleDC(screen);
    Native.BitmapInfo info = new() { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
    nint bitmap = Native.CreateDIBSection(memory, ref info, 0, out nint bits, 0, 0);
    nint previous = Native.SelectObject(memory, bitmap);
    try
    {
        if (!Native.PrintWindow(hwnd, memory, 2)) return null;
        int[] pixels = new int[width * height];
        Marshal.Copy(bits, pixels, 0, pixels.Length);
        for (int i = 0; i < pixels.Length; i++) pixels[i] &= 0xFFFFFF;
        return (pixels, width, height);
    }
    finally
    {
        Native.SelectObject(memory, previous);
        Native.DeleteObject(bitmap);
        Native.DeleteDC(memory);
        Native.ReleaseDC(0, screen);
    }
}

static void Save(int[] pixels, int width, int height, string path)
{
    PngBitmapEncoder encoder = new();
    encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4)));
    using var file = File.Create(path);
    encoder.Save(file);
}

static (int[] Pixels, int Width, int Height) Load(string path)
{
    var decoded = BitmapDecoder.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    FormatConvertedBitmap bgr = new(decoded, PixelFormats.Bgr32, null, 0);
    int[] pixels = new int[bgr.PixelWidth * bgr.PixelHeight];
    bgr.CopyPixels(pixels, bgr.PixelWidth * 4, 0);
    for (int i = 0; i < pixels.Length; i++) pixels[i] &= 0xFFFFFF;
    return (pixels, bgr.PixelWidth, bgr.PixelHeight);
}

static void MakeGif(string[] args)
{
    int Option(string name, int fallback) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? int.Parse(args[i + 1]) : fallback;
    int from = Option("--from", 0), to = Option("--to", int.MaxValue), hold = Option("--hold", 2500), maxDelay = Option("--max-delay", 1200);

    // 그림과 그 그림을 보여 줄 시간(ms)
    List<(string Path, int Delay)> frames = [];
    if (Directory.Exists(args[2]))
    {
        var shots = Directory.GetFiles(args[2], "*.png").Select(p => (Path: p, At: int.Parse(Path.GetFileNameWithoutExtension(p))))
            .Where(s => s.At <= to).OrderBy(s => s.At).ToList();
        // 시작 시각 앞의 마지막 그림이 첫 장이 된다.
        int first = Math.Max(0, shots.FindLastIndex(s => s.At <= from));
        for (int i = first; i < shots.Count; i++)
            frames.Add((shots[i].Path, i + 1 < shots.Count ? Math.Min(maxDelay, shots[i + 1].At - Math.Max(from, shots[i].At)) : hold));
    }
    else
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(args[2]))!;
        foreach (string line in File.ReadAllLines(args[2]).Where(l => l.Trim().Length > 0))
        {
            int cut = line.LastIndexOf(' ');
            frames.Add((Path.Combine(folder, line[..cut].Trim()), int.Parse(line[(cut + 1)..])));
        }
    }
    if (frames.Count == 0) throw new InvalidOperationException("no frames");

    var loaded = frames.Select(f => Load(f.Path)).ToList();
    int width = loaded[0].Width, height = loaded[0].Height;
    if (loaded.Any(f => f.Width != width || f.Height != height)) throw new InvalidOperationException("frames differ in size");

    // 모든 그림에 두루 쓸 색 255개: 그림들을 줄여 한 장에 모은 것에서 고른다(256번째는 "바뀌지 않음"의 자리).
    int step = Math.Max(1, loaded.Count / 12);
    var sample = loaded.Where((_, i) => i % step == 0 || i == loaded.Count - 1).ToList();
    int[] mosaic = new int[width * height * sample.Count];
    for (int i = 0; i < sample.Count; i++) sample[i].Pixels.CopyTo(mosaic, i * width * height);
    var colors = new BitmapPalette(BitmapSource.Create(width, height * sample.Count, 96, 96, PixelFormats.Bgr32, null, mosaic, width * 4), 255).Colors;
    int[] palette = [.. colors.Select(c => (c.R << 16) | (c.G << 8) | c.B)];
    Dictionary<int, byte> nearest = [];
    byte Index(int rgb)
    {
        if (nearest.TryGetValue(rgb, out byte known)) return known;
        int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255, best = 0, distance = int.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            int dr = r - ((palette[i] >> 16) & 255), dg = g - ((palette[i] >> 8) & 255), db = b - (palette[i] & 255);
            int d = dr * dr * 3 + dg * dg * 6 + db * db;
            if (d < distance) (best, distance) = (i, d);
        }
        return nearest[rgb] = (byte)best;
    }

    using var file = File.Create(args[1]);
    using BinaryWriter writer = new(file);
    writer.Write("GIF89a"u8);
    writer.Write((ushort)width);
    writer.Write((ushort)height);
    writer.Write([(byte)0xF7, (byte)0, (byte)0]);
    for (int i = 0; i < 256; i++) writer.Write(i < palette.Length ? [(byte)(palette[i] >> 16), (byte)(palette[i] >> 8), (byte)palette[i]] : new byte[3]);
    writer.Write([(byte)0x21, (byte)0xFF, (byte)11, .. "NETSCAPE2.0"u8, (byte)3, (byte)1, (byte)0, (byte)0, (byte)0]); // 되풀이

    byte[]? shown = null;
    int written = 0;
    for (int f = 0; f < loaded.Count; f++)
    {
        byte[] indexed = new byte[width * height];
        for (int i = 0; i < indexed.Length; i++) indexed[i] = Index(loaded[f].Pixels[i]);

        // 앞 그림과 달라진 곳만 담는다.
        int left = 0, top = 0, right = width - 1, bottom = height - 1;
        if (shown is not null)
        {
            (left, top, right, bottom) = (width, height, -1, -1);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (indexed[y * width + x] != shown[y * width + x])
                        (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            if (right < 0) (left, top, right, bottom) = (0, 0, 0, 0);
        }
        int w = right - left + 1, h = bottom - top + 1;
        byte[] part = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int at = (top + y) * width + left + x;
                part[y * w + x] = shown is not null && indexed[at] == shown[at] ? (byte)255 : indexed[at];
            }

        int delay = Math.Max(2, (int)Math.Round(frames[f].Delay / 10.0));
        writer.Write([(byte)0x21, (byte)0xF9, (byte)4, (byte)(shown is null ? 0x04 : 0x05)]);
        writer.Write((ushort)delay);
        writer.Write([(byte)255, (byte)0, (byte)0x2C]);
        writer.Write((ushort)left);
        writer.Write((ushort)top);
        writer.Write((ushort)w);
        writer.Write((ushort)h);
        writer.Write((byte)0);
        Lzw(writer, part);
        shown = indexed;
        written++;
    }
    writer.Write((byte)0x3B);
    writer.Flush();
    Console.WriteLine($"{written} frames, {width}x{height}, {file.Length / 1024} KB, {frames.Sum(f => f.Delay) / 1000.0:0.0}s");
}

// GIF 의 LZW(코드 8비트부터, 사전이 차면 비운다)
static void Lzw(BinaryWriter writer, byte[] pixels)
{
    const int Clear = 256, End = 257;
    writer.Write((byte)8);
    byte[] block = new byte[255];
    int used = 0, buffer = 0, bits = 0, size = 9, next = End + 1;
    Dictionary<int, int> table = [];
    void Emit(int code)
    {
        buffer |= code << bits;
        bits += size;
        while (bits >= 8)
        {
            block[used++] = (byte)buffer;
            buffer >>= 8;
            bits -= 8;
            if (used == 255)
            {
                writer.Write((byte)255);
                writer.Write(block);
                used = 0;
            }
        }
    }
    Emit(Clear);
    int prefix = pixels[0];
    for (int i = 1; i < pixels.Length; i++)
    {
        int key = (prefix << 8) | pixels[i];
        if (table.TryGetValue(key, out int code))
        {
            prefix = code;
            continue;
        }
        Emit(prefix);
        if (next == 4096)
        {
            Emit(Clear);
            table.Clear();
            (next, size) = (End + 1, 9);
        }
        else
        {
            if (next >= 1 << size) size++;
            table[key] = next++;
        }
        prefix = pixels[i];
    }
    Emit(prefix);
    Emit(End);
    if (bits > 0) block[used++] = (byte)buffer;
    if (used > 0)
    {
        writer.Write((byte)used);
        writer.Write(block, 0, used);
    }
    writer.Write((byte)0);
}

static class Native
{
    public delegate bool EnumProc(nint hwnd, nint state);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant, Colors; }
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, nint state);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint hwnd, nint dc, int flags);
    [DllImport("user32.dll")] public static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, int usage, out nint bits, nint section, int offset);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
}
