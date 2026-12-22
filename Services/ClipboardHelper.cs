using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClaudeAccountSwitcher.Services;

/// <summary>클립보드 쓰기. 다른 프로그램이 잠깐 잡고 있어 실패하는 경우(CLIPBRD_E_CANT_OPEN)를 몇 번 재시도한다.</summary>
public static class ClipboardHelper
{
    public static bool TrySetText(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (COMException) { Thread.Sleep(30); }
            catch { return false; }
        }
        return false;
    }

    /// <summary>
    /// 클립보드에 든 그림(화면 캡처 · 브라우저의 "이미지 복사")을 PNG 파일로 적고 그 경로를 돌려준다. 그림이 없으면 null.
    /// 터미널에는 그림을 붙여넣을 수 없으므로, 파일로 적어 그 경로를 넣는다 — claude 는 그림 파일의 경로를 첨부로 읽는다.
    /// </summary>
    public static string? TrySaveImage(string folder)
    {
        try { return SaveImage(Clipboard.GetDataObject(), folder); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null; // 클립보드가 잠겼거나 읽을 수 없는 그림
        }
    }

    /// <summary>주어진 데이터에 그림이 있으면 PNG 파일로 적는다(<see cref="TrySaveImage"/> 의 본체 — 클립보드 없이 시험할 수 있다).</summary>
    public static string? SaveImage(IDataObject? data, string folder)
    {
        if (data is null) return null;

        // 프로그램이 PNG 를 그대로 올려 두었으면(캡처 도구 · 브라우저) 그것을 쓴다 — 투명도까지 그대로다.
        byte[]? png = data.GetDataPresent("PNG") && data.GetData("PNG") is Stream stream ? ReadAll(stream) : null;
        if (png is null && data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
        {
            // 클립보드의 비트맵은 알파 자리가 0 으로 채워진 채 오는 일이 흔하다 — 그대로 적으면 통째로 투명한 그림이 된다. 알파를 뗀다.
            FormatConvertedBitmap opaque = new(bitmap, PixelFormats.Bgr24, null, 0);
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(opaque));
            using MemoryStream buffer = new();
            encoder.Save(buffer);
            png = buffer.ToArray();
        }
        if (png is not { Length: > 0 }) return null;

        Directory.CreateDirectory(folder);
        foreach (FileInfo old in new DirectoryInfo(folder).GetFiles("*.png").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
        {
            try { old.Delete(); } catch (IOException) { /* 열려 있다 — 다음에 */ }
        }

        string path = Path.Combine(folder, $"pasted-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        File.WriteAllBytes(path, png);
        return path;
    }

    private static byte[] ReadAll(Stream stream)
    {
        using MemoryStream copy = new();
        if (stream.CanSeek) stream.Position = 0;
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
