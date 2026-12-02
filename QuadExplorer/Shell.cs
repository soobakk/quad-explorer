using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace QuadExplorer;

/// <summary>폴더 트리 한 줄 (TreeViewNode.Content)</summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class NavItem : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Glyph { get; set; } = "";
    public bool Pinned { get; set; }
    public bool IsSep { get; set; }
    public bool UseFolderColor { get; set; } = true;

    public double PinOpacity => Pinned ? 0.55 : 0;
    public Visibility RowVis => IsSep ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SepVis => IsSep ? Visibility.Visible : Visibility.Collapsed;
    public Brush IconBrush => UseFolderColor ? Theme.FolderBrush : Theme.FileBrush;

    /// <summary>하위 폴더 항목 표시가 켜진 폴더 아래 줄 → 목록 '위치' 칸과 같은 색</summary>
    bool inFlat;
    public bool InFlat
    {
        get => inFlat;
        set { if (inFlat == value) return; inFlat = value; Raise(nameof(RowBrush)); }
    }
    public Brush RowBrush => inFlat ? Theme.FlatBrush : Theme.Transparent;

    /// <summary>설정의 '폴더 트리 줄 간격'. 바꾸면 RaiseRowHeight로 바로 반영</summary>
    public double RowHeight => Theme.TreeRowHeight;
    public void RaiseRowHeight() => Raise(nameof(RowHeight));

    ImageSource? thumb;
    public ImageSource? Thumb
    {
        get => thumb;
        set { thumb = value; Raise(nameof(Thumb)); Raise(nameof(GlyphOpacity)); }
    }
    public double GlyphOpacity => thumb == null ? 1 : 0;

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    public override string ToString() => Name;
}

/// <summary>셸(COM) 호출은 계속 살아 있는 STA 스레드 하나에서만 (스레드가 끝나면 COM 개체가 풀려서 다음 호출이 깨짐)</summary>
/// <summary>STA 작업 스레드 (셸 COM용)</summary>
public sealed class StaWorker
{
    readonly System.Collections.Concurrent.BlockingCollection<Action> queue = new();
    public StaWorker(string name)
    {
        var th = new Thread(() => { foreach (var a in queue.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = name };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
    }
    public Task<T> Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }
}

public static class Sta
{
    static readonly System.Collections.Concurrent.BlockingCollection<Action> Queue = new();
    static Sta()
    {
        var th = new Thread(() => { foreach (var a in Queue.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "ShellSTA" };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
    }
    public static Task<T> Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>윈도 탐색기의 즐겨찾기(빠른 액세스) 고정 목록. 탐색기와 같은 목록을 쓰므로 여기서 고정하면 탐색기에도, 탐색기에서 고정하면 여기에도 보인다.</summary>
public static class Pins
{
    const string QuickAccess = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";
    public static List<(string Name, string Path)> Items { get; private set; } = new();
    public static event Action? Changed;

    static dynamic? shellObj;   // STA 스레드 안에서만 사용
    internal static dynamic NewShell() => shellObj ??= Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;

    public static bool IsPinned(string p) => Items.Any(x => Places.Same(x.Path, p));

    public static async Task Refresh()
    {
        Log.Trace("pins refresh");
        try { Items = await Sta.Run(Read); Log.Trace($"pins read {Items.Count}"); }
        catch (Exception ex) { Log.Crash("Pins.Read", ex); }
        Changed?.Invoke();
    }

    static List<(string, string)> Read()
    {
        var res = new List<(string, string)>();
        dynamic shell = NewShell();
        dynamic? folder = shell.NameSpace(QuickAccess);
        if (folder == null) return res;
        dynamic items = folder.Items();
        int n = items.Count;
        for (int i = 0; i < n; i++)
        {
            dynamic it = items.Item(i);
            try
            {
                if (!(bool)it.IsFolder) continue;
                bool pinned = true;
                try { object v = it.ExtendedProperty("System.Home.IsPinned"); if (v is bool b) pinned = b; } catch { }
                if (!pinned) continue;
                res.Add(((string)it.Name, (string)it.Path));
            }
            catch { }
        }
        return res;
    }

    public static async Task Pin(string path)
    {
        await Sta.Run(() =>
        {
            dynamic shell = NewShell();
            dynamic? f = shell.NameSpace(path);
            if (f == null) throw new InvalidOperationException("폴더를 열 수 없어요");
            f.Self.InvokeVerb("pintohome");
            return 0;
        });
        await Task.Delay(400);
        await Refresh();
    }

    public static async Task Unpin(string path)
    {
        await Sta.Run(() =>
        {
            dynamic shell = NewShell();
            dynamic? qa = shell.NameSpace(QuickAccess);
            if (qa == null) return 0;
            dynamic items = qa.Items();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic it = items.Item(i);
                if (string.Equals((string)it.Path, path, StringComparison.OrdinalIgnoreCase)) { it.InvokeVerb("unpinfromhome"); break; }
            }
            return 0;
        });
        await Task.Delay(400);
        await Refresh();
    }
}

/// <summary>옆 칸 미리보기용 큰 그림. 윈도가 직접 푸는 형식은 원본에서 칸 크기로, 나머지(TGA·DDS·PSD 등)는 셸 썸네일로</summary>
public static class ImagePreview
{
    static readonly HashSet<string> Native = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp" };
    static readonly HashSet<string> ViaShell = new(StringComparer.OrdinalIgnoreCase)
        { ".tga", ".dds", ".psd", ".exr", ".hdr", ".svg", ".dng", ".cr2", ".nef", ".arw" };
    const long MaxBytes = 300L << 20;

    public static bool IsNative(string path) => Native.Contains(System.IO.Path.GetExtension(path));

    public static bool IsImage(string path)
    {
        var e = System.IO.Path.GetExtension(path);
        return Native.Contains(e) || ViaShell.Contains(e);
    }

    /// <summary>w×h(논리 픽셀) 안에 들어가게. 원본 크기(W,H)는 알 때만</summary>
    public static async Task<(ImageSource? Src, int W, int H)> Load(string path, int w, int h, double scale)
    {
        if (Native.Contains(System.IO.Path.GetExtension(path)))
        {
            try
            {
                var bytes = await Task.Run(() => new FileInfo(path).Length <= MaxBytes ? File.ReadAllBytes(path) : null);
                if (bytes != null)
                {
                    var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    using (var dw = new Windows.Storage.Streams.DataWriter(mem)) { dw.WriteBytes(bytes); await dw.StoreAsync(); dw.DetachStream(); }
                    mem.Seek(0);
                    var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(mem);
                    int ow = (int)dec.OrientedPixelWidth, oh = (int)dec.OrientedPixelHeight;
                    // 칸보다 작으면 원래 크기로 (늘려서 흐리게 만들지 않음)
                    double fit = Math.Min(1, Math.Min(w * scale / ow, h * scale / oh));
                    mem.Seek(0);
                    var bmp = new BitmapImage { DecodePixelType = DecodePixelType.Physical, DecodePixelWidth = Math.Max(1, (int)(ow * fit)) };
                    await bmp.SetSourceAsync(mem);
                    return (bmp, ow, oh);
                }
            }
            catch (Exception ex) { Log.Trace($"preview decode {path}: {ex.Message}"); }
        }
        return (await Thumbs.Get(path, false, Math.Max(w, h), scale), 0, 0);
    }
}

/// <summary>옆 칸 미리보기용 텍스트. 앞부분만 읽고, UTF-8(BOM)·UTF-16·한국어(CP949)를 알아서</summary>
public static class TextPreview
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".conf", ".csv", ".tsv", ".srt", ".smi",
        ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".html", ".htm", ".css", ".c", ".cpp", ".h", ".hpp", ".java", ".kt", ".go", ".rs", ".lua",
        ".sql", ".toml", ".bat", ".cmd", ".ps1", ".sh", ".ahk", ".glsl", ".hlsl", ".shader", ".usf", ".ush", ".gitignore", ".editorconfig",
        ".csproj", ".sln", ".props", ".xaml", ".reg", ".nfo",
    };
    public const int MaxBytes = 64 * 1024;
    const int MaxLines = 400;

    static TextPreview() => System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

    public static bool IsText(string path) => Exts.Contains(System.IO.Path.GetExtension(path));

    /// <summary>파일 앞부분 텍스트. 바이너리로 보이면 null</summary>
    public static Task<string?> Load(string path) => Task.Run<string?>(() =>
    {
        byte[] buf;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            buf = new byte[(int)Math.Min(MaxBytes, fs.Length)];
            int n = 0, r;
            while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
            if (n < buf.Length) Array.Resize(ref buf, n);
        }
        string s;
        if (buf.Length >= 2 && (buf[0] == 0xFF && buf[1] == 0xFE || buf[0] == 0xFE && buf[1] == 0xFF))
            s = (buf[0] == 0xFF ? System.Text.Encoding.Unicode : System.Text.Encoding.BigEndianUnicode).GetString(buf, 2, buf.Length - 2 & ~1);
        else
        {
            if (Array.IndexOf(buf, (byte)0, 0, Math.Min(buf.Length, 8192)) >= 0) return null;
            int start = buf.Length >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF ? 3 : 0;
            try { s = new System.Text.UTF8Encoding(false, true).GetString(buf, start, buf.Length - start); }
            catch (System.Text.DecoderFallbackException)
            {
                // 잘린 끝 글자 때문일 수 있으니 끝 3바이트를 빼고 다시, 그래도 안 되면 한국어(CP949)
                try { s = new System.Text.UTF8Encoding(false, true).GetString(buf, start, Math.Max(0, buf.Length - start - 3)); }
                catch (System.Text.DecoderFallbackException) { s = System.Text.Encoding.GetEncoding(949).GetString(buf); }
            }
        }
        var lines = s.Replace("\r\n", "\n").Split('\n');
        return lines.Length > MaxLines ? string.Join("\n", lines.Take(MaxLines)) : string.Join("\n", lines);
    });
}

/// <summary>옆 칸 미리보기 결과. Text가 있으면 글자, 아니면 그림(PxW×PxH 실제 픽셀). Info는 상태 줄에 붙일 말</summary>
public sealed record PreviewResult(ImageSource? Src, int PxW, int PxH, string? Text, List<string> Info, bool IsIcon = false);

/// <summary>모든 파일 미리보기: 그림 → 텍스트(확장자) → PDF → 셸 썸네일(동영상·PSD·문서 등) → 내용이 텍스트면 텍스트 → 아이콘</summary>
public static class FilePreview
{
    const uint RecallOnDataAccess = 0x400000, RecallOnOpen = 0x40000;

    /// <summary>w×h: 보여 줄 자리(논리 픽셀)</summary>
    public static async Task<PreviewResult> Load(string path, long size, int w, int h, double scale)
    {
        var info = new List<string>();
        var ext = System.IO.Path.GetExtension(path);
        // 클라우드 자리표시 파일(OneDrive 온라인 전용 등)은 내용을 읽으면 내려받기가 시작되므로 셸 썸네일·아이콘만
        // 네트워크 경로는 예전처럼 텍스트·그림만 (느린 서버에서 셸 썸네일·PDF를 기다리지 않게)
        bool unc = Places.IsUnc(path);
        bool cloud = !unc && await Task.Run(() =>
        {
            try { return ((uint)File.GetAttributes(path) & (RecallOnDataAccess | RecallOnOpen)) != 0; } catch { return false; }
        });

        if (!cloud && TextPreview.IsText(path))
        {
            var t = await SafeText(path);
            if (t == null) info.Add("텍스트로 읽을 수 없는 파일");
            else if (size > TextPreview.MaxBytes) info.Add($"앞부분 {Places.Human(TextPreview.MaxBytes)}만");
            return new(null, 0, 0, t ?? "", info);
        }
        if (!cloud && ImagePreview.IsNative(path))
        {
            var r = await ImagePreview.Load(path, w, h, scale);
            if (r.Src != null) { info.Add($"{r.W:N0} × {r.H:N0}"); return new(r.Src, r.W, r.H, null, info); }
        }
        if (unc) { info.Add("미리 보기 없음"); return new(null, 0, 0, null, info, true); }
        if (!cloud && ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var r = await PdfFirstPage(path, w, h, scale);
            if (r.Src != null) { info.Add($"{r.Pages:N0}쪽 중 1쪽"); return new(r.Src, r.W, r.H, null, info); }
        }
        int req = (int)Math.Ceiling(Math.Max(w, h) * scale);
        var th = await Thumbs.GetBig(path, req, ShellImage.ThumbnailOnly);
        if (th.Src != null) return new(th.Src, th.W, th.H, null, info);
        if (!cloud && size > 0)
        {
            var t = await SafeText(path);
            if (t != null && LooksText(t))
            {
                if (size > TextPreview.MaxBytes) info.Add($"앞부분 {Places.Human(TextPreview.MaxBytes)}만");
                return new(null, 0, 0, t, info);
            }
        }
        var ic = await Thumbs.GetBig(path, (int)Math.Ceiling(256 * Math.Min(scale, 1.0)), ShellImage.IconOnly);
        info.Add(cloud ? "클라우드 파일 (내려받지 않음)" : "미리 보기 없음");
        return new(ic.Src, ic.W, ic.H, null, info, true);
    }

    static async Task<string?> SafeText(string path)
    {
        try { return await TextPreview.Load(path); }
        catch (Exception ex) { Log.Trace($"preview text {path}: {ex.Message}"); return null; }
    }

    /// <summary>제어 문자가 거의 없으면 텍스트로 봄 (CP949로 억지로 푼 바이너리 거르기)</summary>
    static bool LooksText(string s)
    {
        if (s.Length == 0) return false;
        int n = Math.Min(s.Length, 4096), bad = 0;
        for (int i = 0; i < n; i++) { char c = s[i]; if (c < 32 && c != '\n' && c != '\r' && c != '\t' || c == '\uFFFD') bad++; }
        return bad * 100 < n;
    }

    /// <summary>윈도 내장 PDF 엔진(Windows.Data.Pdf)으로 첫 쪽을 칸 크기에 맞춰 그림</summary>
    static async Task<(ImageSource? Src, int W, int H, uint Pages)> PdfFirstPage(string path, int w, int h, double scale)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            if (doc.PageCount == 0) return (null, 0, 0, 0);
            using var page = doc.GetPage(0);
            var sz = page.Size;   // DIP
            double fit = Math.Min(w / sz.Width, h / sz.Height);
            uint pw = (uint)Math.Max(1, sz.Width * fit * scale), ph = (uint)Math.Max(1, sz.Height * fit * scale);
            var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(mem, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = pw, DestinationHeight = ph });
            mem.Seek(0);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(mem);
            return (bmp, (int)pw, (int)ph, doc.PageCount);
        }
        catch (Exception ex) { Log.Trace($"preview pdf {path}: {ex.Message}"); return (null, 0, 0, 0); }
    }
}

/// <summary>실제 셸 아이콘/썸네일. 동시에 몇 개씩만, 스트림은 메모리로 복사해서 디코딩.</summary>
public static class Thumbs
{
    static readonly SemaphoreSlim Gate = new(3);
    public static int Failures, Done;

    static readonly StaWorker[] Workers = { new("Thumb1"), new("Thumb2"), new("Thumb3") };
    static int rr;

    /// <summary>scale: 화면 배율(RasterizationScale). wanted가 false를 돌려주면 차례가 와도 만들지 않음</summary>
    public static async Task<ImageSource?> Get(string path, bool isFolder, int px, double scale = 2, Func<bool>? wanted = null)
    {
        if (Places.IsUnc(path) || path.StartsWith("::")) return null;
        await Gate.WaitAsync();
        if (wanted != null && !wanted()) { Gate.Release(); return null; }
        try
        {
            // 1순위: 탐색기와 같은 방식(IShellItemImageFactory)으로 투명도 있는 그림을 직접 받음
            int req = Math.Min(1280, Math.Max(32, (int)Math.Ceiling(px * scale)));
            var w = Workers[Interlocked.Increment(ref rr) % Workers.Length];
            var sbm = await w.Run(() => ShellImage.Get(path, req));
            if (sbm != null)
            {
                var src = new SoftwareBitmapSource();
                await src.SetBitmapAsync(sbm);
                if (Interlocked.Increment(ref Done) % 50 == 1) Log.Trace($"thumb ok(shell) #{Done} {px}px {path}");
                return src;
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref Failures) <= 5) Log.Trace($"shell thumb fail {path}: {ex.GetType().Name} {ex.Message}");
        }
        finally { Gate.Release(); }
        return await GetViaStorage(path, isFolder, px);
    }

    /// <summary>옆 칸 미리보기용 큰 그림 (flags: ShellImage.ThumbnailOnly / IconOnly). 실제 픽셀 크기도 돌려줌</summary>
    public static async Task<(ImageSource? Src, int W, int H)> GetBig(string path, int px, int flags)
    {
        if (Places.IsUnc(path) || path.StartsWith("::")) return (null, 0, 0);
        try
        {
            var w = Workers[Interlocked.Increment(ref rr) % Workers.Length];
            var sbm = await w.Run(() => ShellImage.Get(path, Math.Clamp(px, 32, 1600), 1, flags));
            if (sbm == null) return (null, 0, 0);
            var src = new SoftwareBitmapSource();
            await src.SetBitmapAsync(sbm);
            return (src, sbm.PixelWidth, sbm.PixelHeight);
        }
        catch (Exception ex) { Log.Trace($"preview shell {(flags == ShellImage.IconOnly ? "icon" : "thumb")} {path}: {ex.Message}"); return (null, 0, 0); }
    }

    /// <summary>끌기 그림: 작은 반투명 그림 (DragUIOverride에 바로 넣는 SoftwareBitmap)</summary>
    public static async Task<Windows.Graphics.Imaging.SoftwareBitmap?> GetDragBitmap(string path, int px)
    {
        if (Places.IsUnc(path) || path.StartsWith("::")) return null;
        try { return await Workers[Interlocked.Increment(ref rr) % Workers.Length].Run(() => ShellImage.Get(path, px, 0.7)); }
        catch (Exception ex) { Log.Trace($"drag image fail {path}: {ex.Message}"); return null; }
    }

    /// <summary>예비: WinRT StorageItemThumbnail</summary>
    static async Task<ImageSource?> GetViaStorage(string path, bool isFolder, int px)
    {
        await Gate.WaitAsync();
        try
        {
            IStorageItemProperties item = isFolder
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
            var mode = px <= 24 ? ThumbnailMode.ListView : ThumbnailMode.SingleItem;
            uint req = (uint)Math.Max(32, px * 2);
            byte[] bytes;
            using (var thumb = await item.GetThumbnailAsync(mode, req, ThumbnailOptions.UseCurrentScale))
            {
                if (thumb == null || thumb.Size == 0) return null;
                bytes = new byte[thumb.Size];
                using var reader = new Windows.Storage.Streams.DataReader(thumb.GetInputStreamAt(0));
                await reader.LoadAsync((uint)thumb.Size);
                reader.ReadBytes(bytes);
            }
            ImageSource result;
            var sb = DecodeBmp32(bytes);
            if (sb != null)
            {
                // 아이콘·폴더 썸네일은 투명도가 든 BMP로 오는데, BitmapImage는 투명도를 버려서 배경이 검게 나옴 → 직접 풀어서 표시
                var src = new SoftwareBitmapSource();
                await src.SetBitmapAsync(sb);
                result = src;
            }
            else
            {
                var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var w = new Windows.Storage.Streams.DataWriter(mem)) { w.WriteBytes(bytes); await w.StoreAsync(); w.DetachStream(); }
                mem.Seek(0);
                var bmp = new BitmapImage { DecodePixelWidth = Math.Max(16, px * 2), DecodePixelType = DecodePixelType.Logical };
                await bmp.SetSourceAsync(mem);
                result = bmp;
            }
            if (Interlocked.Increment(ref Done) % 50 == 1) Log.Trace($"thumb ok #{Done} {px}px {path}");
            return result;
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref Failures) <= 5) Log.Trace($"thumb fail {path}: {ex.GetType().Name} {ex.Message}");
            return null;
        }
        finally { Gate.Release(); }
    }

    /// <summary>32비트 BMP(투명도 포함)를 미리 곱한 BGRA SoftwareBitmap으로. 32비트가 아니면 null.</summary>
    static Windows.Graphics.Imaging.SoftwareBitmap? DecodeBmp32(byte[] b)
    {
        try
        {
            if (b.Length < 54 || b[0] != (byte)'B' || b[1] != (byte)'M') return null;
            int off = BitConverter.ToInt32(b, 10);
            int w = BitConverter.ToInt32(b, 18), h = BitConverter.ToInt32(b, 22);
            short bpp = BitConverter.ToInt16(b, 28);
            if (bpp != 32 || w <= 0 || h == 0) return null;
            bool bottomUp = h > 0; h = Math.Abs(h);
            int stride = w * 4;
            if (off + stride * h > b.Length) return null;
            var px = new byte[stride * h];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(b, off + (bottomUp ? h - 1 - y : y) * stride, px, y * stride, stride);
            FixAlpha(px);
            return Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(px),
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        }
        catch { return null; }
    }

    /// <summary>알파가 전부 0이면 불투명으로, 미리 곱하지 않은 값이면 미리 곱해서 BGRA premultiplied로 맞춤</summary>
    public static void FixAlpha(byte[] px)
    {
        {
            bool anyAlpha = false, straight = false;
            for (int i = 0; i < px.Length; i += 4)
            {
                byte a = px[i + 3];
                if (a != 0) anyAlpha = true;
                if (px[i] > a || px[i + 1] > a || px[i + 2] > a) straight = true;
            }
            if (!anyAlpha) { for (int i = 3; i < px.Length; i += 4) px[i] = 255; }
            else if (straight)
            {
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    px[i] = (byte)(px[i] * a / 255); px[i + 1] = (byte)(px[i + 1] * a / 255); px[i + 2] = (byte)(px[i + 2] * a / 255);
                }
            }
        }
    }
}

/// <summary>.lnk 바로 가기의 대상 경로</summary>
public static class Shortcuts
{
    public static Task<string?> Target(string lnk) => Sta.Run<string?>(() =>
    {
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic sc = sh.CreateShortcut(lnk);
            string t = sc.TargetPath;
            return string.IsNullOrWhiteSpace(t) ? null : t;
        }
        catch { return null; }
    });
}


/// <summary>설정 (AppState에 저장)</summary>
public static class Settings
{
    /// <summary>휴대폰·카메라 같은 연결된 기기를 내 PC에 표시</summary>
    public static bool ShowDevices = true;
    /// <summary>왼쪽 목록에서 숨긴 휴대폰·클라우드 위치 (앱에서만 숨김, 윈도 연결은 그대로)</summary>
    public static HashSet<string> HiddenRoots = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>사용자가 직접 추가한 휴대폰·네트워크 위치</summary>
    public static List<Places.NavRoot> CustomRoots = new();
    /// <summary>휴대폰·클라우드 위치의 바꾼 표시 이름 (경로 → 이름)</summary>
    public static Dictionary<string, string> RootNames = new(StringComparer.OrdinalIgnoreCase);
    public static string RootName(string path, string fallback) => RootNames.TryGetValue(path, out var name) && !string.IsNullOrWhiteSpace(name) ? name : fallback;
    public static event Action? Changed;
    public static void Raise() => Changed?.Invoke();
    /// <summary>폴더를 파일 아래에 표시 (정렬 기준과 무관하게)</summary>
    public static bool FoldersLast;
    /// <summary>숨김 항목 표시 (보호된 운영 체제 파일 = 숨김+시스템은 계속 숨김)</summary>
    public static bool ShowHidden;
    /// <summary>FoldersLast·ShowHidden이 바뀌면 모든 칸이 다시 읽음</summary>
    public static event Action? ViewChanged;
    public static void RaiseView() => ViewChanged?.Invoke();
}

/// <summary>휴대폰(MTP) 같은 일반 폴더가 아닌 셸 위치. 경로는 셸 파싱 이름("::{...}\...")</summary>
public static class ShellNs
{
    const string MyComputer = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Parents = new(StringComparer.OrdinalIgnoreCase);

    public static bool Is(string p) => p.StartsWith("::{");
    public static string Name(string p) => Names.TryGetValue(p, out var n) ? n : "기기";
    public static string Parent(string p) => Parents.TryGetValue(p, out var n) ? n : Places.PC;

    static FileItem Make(dynamic it, string parent, bool device)
    {
        string name = it.Name, path = it.Path;
        bool folder = it.IsFolder;
        long size = -1; DateTime mod = default; string type = "";
        if (!folder) { try { size = Convert.ToInt64((object)it.Size); } catch { } }
        try { object d = it.ModifyDate; if (d is DateTime dt && dt.Year > 1980) mod = dt; } catch { }
        try { type = it.Type; } catch { }
        Names[path] = name;
        Parents[path] = parent;
        return new FileItem { Name = name, Path = path, IsFolder = folder, IsDevice = device, Size = size, Modified = mod, TypeName = device ? "휴대용 장치" : (folder ? "파일 폴더" : type) };
    }

    /// <summary>내 PC 아래의 휴대폰·카메라 같은 기기 (최대 3초)</summary>
    static Task<List<FileItem>>? devTask;
    static DateTime devAt;
    static readonly object DevGate = new();

    public static List<FileItem> Devices(bool includeHidden = false)
    {
        if (!includeHidden && !Settings.ShowDevices) return new();
        // 네 칸이 동시에 물어도 셸 열거는 한 번만 (2초 동안 결과 공유) → 셸 스레드·스레드풀이 밀리지 않게
        Task<List<FileItem>> t;
        lock (DevGate)
        {
            if (devTask == null || devTask.IsCompleted && DateTime.UtcNow - devAt > TimeSpan.FromSeconds(2))
            {
                devTask = ReadDevices();
                devAt = DateTime.UtcNow;
            }
            t = devTask;
        }
        try
        {
            var devices = (t.Wait(3000) ? t.Result : new())
                .Select(d => new FileItem { Name = Settings.RootName(d.Path, d.Name), Path = d.Path, IsFolder = d.IsFolder, IsDevice = d.IsDevice, Size = d.Size, Modified = d.Modified, TypeName = d.TypeName })
                .ToList();
            return includeHidden ? devices : devices.Where(d => !Settings.HiddenRoots.Contains(d.Path)).ToList();
        }
        catch (Exception ex) { Log.Crash("Devices", ex); return new(); }
    }

    static Task<List<FileItem>> ReadDevices() => Sta.Run(() =>
        {
            var res = new List<FileItem>();
            dynamic? f = Pins.NewShell().NameSpace(17);
            if (f == null) return res;
            dynamic items = f.Items();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    dynamic it = items.Item(i);
                    if ((bool)it.IsFileSystem || !(bool)it.IsFolder) continue;
                    string path = it.Path;
                    if (!Is(path)) continue;
                    res.Add(Make(it, Places.PC, true));
                }
                catch { }
            }
            return res;
        });

    public static List<FileItem> List(string path)
    {
        var t = Sta.Run(() =>
        {
            var res = new List<FileItem>();
            dynamic? f = Pins.NewShell().NameSpace(path);
            if (f == null) throw new DirectoryNotFoundException("기기 폴더를 열 수 없어요. 휴대폰이 연결돼 있고 '파일 전송' 모드인지 확인하세요.");
            dynamic items = f.Items();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                try { res.Add(Make(items.Item(i), path, false)); } catch { }
            }
            return res;
        });
        return t.GetAwaiter().GetResult();
    }

    /// <summary>주소줄 단계 (내 PC부터)</summary>
    public static Task<List<(string Name, string Path)>> Chain(string path) => Sta.Run(() =>
    {
        var list = new List<(string, string)>();
        try
        {
            dynamic? f = Pins.NewShell().NameSpace(path);
            int guard = 0;
            while (f != null && guard++ < 40)
            {
                string sp = f.Self.Path;
                if (string.Equals(sp, MyComputer, StringComparison.OrdinalIgnoreCase)) break;
                string title = f.Title;
                Names[sp] = title;
                list.Insert(0, (title, sp));
                dynamic? parent = f.ParentFolder;
                if (parent != null)
                {
                    string pp = parent.Self.Path;
                    Parents[sp] = string.Equals(pp, MyComputer, StringComparison.OrdinalIgnoreCase) ? Places.PC : pp;
                }
                f = parent;
            }
        }
        catch (Exception ex) { Log.Crash("ShellChain", ex); }
        list.Insert(0, (Places.PcName, Places.PC));
        return list;
    });

    /// <summary>기기 안의 파일 열기 (탐색기처럼 임시로 복사해서 기본 앱으로)</summary>
    public static Task Open(string parent, string itemPath) => Sta.Run(() =>
    {
        dynamic? f = Pins.NewShell().NameSpace(parent);
        if (f == null) return 0;
        dynamic items = f.Items();
        int n = items.Count;
        for (int i = 0; i < n; i++)
        {
            dynamic it = items.Item(i);
            if (string.Equals((string)it.Path, itemPath, StringComparison.OrdinalIgnoreCase)) { it.InvokeVerb(); break; }
        }
        return 0;
    });
}


/// <summary>탐색기와 같은 경로로 아이콘/썸네일을 HBITMAP(32비트, 투명도 포함)으로 받아 SoftwareBitmap으로 변환. STA 스레드에서 호출.</summary>
public static class ShellImage
{
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [System.Runtime.InteropServices.PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid riid,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Interface)] out object ppv);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int c, out BITMAP bm);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    static readonly Guid IID_Factory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    /// <summary>opacity &lt; 1이면 반투명으로 (끌기 그림용, 미리 곱한 알파라 모든 채널에 곱함)</summary>
    public const int ThumbnailOnly = 0x08, IconOnly = 0x04;

    public static Windows.Graphics.Imaging.SoftwareBitmap? Get(string path, int size, double opacity = 1, int flags = 0)
    {
        SHCreateItemFromParsingName(path, IntPtr.Zero, IID_Factory, out object o);
        var f = (IShellItemImageFactory)o;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            // 0 = SIIGBF_RESIZETOFIT: 썸네일이 있으면 썸네일, 없으면 아이콘
            // ThumbnailOnly = 썸네일 없으면 실패, IconOnly = 아이콘만
            int hr = f.GetImage(new SIZE { cx = size, cy = size }, flags, out hbm);
            if (hr != 0 || hbm == IntPtr.Zero) return null;
            if (GetObject(hbm, System.Runtime.InteropServices.Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0) return null;
            var bi = new BITMAPINFOHEADER { biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var px = new byte[w * h * 4];
            var dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            if (bm.bmBitsPixel < 32) { for (int i = 3; i < px.Length; i += 4) px[i] = 255; }
            else Thumbs.FixAlpha(px);
            if (opacity < 1) for (int i = 0; i < px.Length; i++) px[i] = (byte)(px[i] * opacity);
            return Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(
                System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(px),
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(f);
        }
    }
}

/// <summary>윈도 탐색기와 같은 우클릭 메뉴 (IContextMenu). 압축 풀기, 7-Zip, 보내기, 속성 등 설치된 셸 확장이 전부 나온다.</summary>
public static class ShellMenu
{
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("000214E6-0000-0000-C000-000000000046"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr ppidl, ref uint attr);
        void EnumObjects(IntPtr hwnd, int flags, out IntPtr ppenum);
        void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [System.Runtime.InteropServices.PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint cidl, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        void GetUIObjectOf(IntPtr hwndOwner, uint cidl, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
        void GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr pName);
        void SetNameOf(IntPtr hwnd, IntPtr pidl, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string name, uint flags, out IntPtr ppidlOut);
    }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("000214e4-0000-0000-c000-000000000046"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [System.Runtime.InteropServices.PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [System.Runtime.InteropServices.PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [System.Runtime.InteropServices.PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
    }
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("000214f4-0000-0000-c000-000000000046"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        [System.Runtime.InteropServices.PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [System.Runtime.InteropServices.PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [System.Runtime.InteropServices.PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
        [System.Runtime.InteropServices.PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        [System.Runtime.InteropServices.PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [System.Runtime.InteropServices.PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [System.Runtime.InteropServices.PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
        [System.Runtime.InteropServices.PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStr)] public string? lpParameters;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStr)] public string? lpTitle;
        public IntPtr lpVerbW;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string? lpParametersW;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string? lpDirectoryW;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] public string? lpTitleW;
        public POINT ptInvoke;
    }

    delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern int SHBindToParent(IntPtr pidl, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv, out IntPtr ppidlLast);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern int SHGetDesktopFolder(out IntPtr ppshf);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern IntPtr ILFindLastID(IntPtr pidl);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr hMenu);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool InsertMenu(IntPtr hMenu, uint uPosition, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr hMenu);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [System.Runtime.InteropServices.DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);
    [System.Runtime.InteropServices.DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");
    const uint CMF_NORMAL = 0, CMF_EXTENDEDVERBS = 0x100, CMF_CANRENAME = 0x10;
    const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    const uint MF_STRING = 0, MF_SEPARATOR = 0x800, MF_BYPOSITION = 0x400, MF_CHECKED = 0x8;
    /// <summary>앱 전용 메뉴 ID 시작 — 셸 명령 범위(1~0x7FFF) 밖</summary>
    const int ID_APP_FIRST = 0x8001;
    /// <summary>앱 전용 항목을 골랐을 때 Show가 돌려주는 verb</summary>
    public const string AppVerb = "::app";

    /// <summary>셸 메뉴 맨 위에 붙이는 앱 전용 항목. null은 구분선</summary>
    public sealed record AppItem(string Text, Action Run, bool Checked = false);
    const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_SHIFT_DOWN = 0x10000000, CMIC_MASK_CONTROL_DOWN = 0x40000000;
    const uint WM_INITMENUPOPUP = 0x117, WM_DRAWITEM = 0x2B, WM_MEASUREITEM = 0x2C, WM_MENUCHAR = 0x120;

    static IContextMenu2? cm2;
    static IContextMenu3? cm3;
    static SubclassProc? proc;   // GC가 지우지 않게 붙잡아 둠
    static IntPtr hookedHwnd;

    static void Hook(IntPtr hwnd)
    {
        if (hookedHwnd == hwnd) return;
        try
        {
            proc ??= WndProc;
            if (SetWindowSubclass(hwnd, proc, (UIntPtr)0x5145, UIntPtr.Zero)) hookedHwnd = hwnd;
        }
        catch (Exception ex) { Log.Crash("MenuHook", ex); }
    }

    /// <summary>"보내기", "새로 만들기" 같은 하위 메뉴는 메뉴 메시지를 셸 확장에 넘겨줘야 채워짐</summary>
    static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        try
        {
            if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
            {
                if (cm3 != null && cm3.HandleMenuMsg2(msg, wParam, lParam, out var r) == 0) return r;
                if (cm2 != null && msg != WM_MENUCHAR && cm2.HandleMenuMsg(msg, wParam, lParam) == 0) return IntPtr.Zero;
            }
        }
        catch { }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    static string GetVerb(IContextMenu cm, uint id)
    {
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(1024);
        try
        {
            System.Runtime.InteropServices.Marshal.WriteInt16(buf, 0);
            return cm.GetCommandString((UIntPtr)id, 4 /* GCS_VERBW */, IntPtr.Zero, buf, 500) == 0
                ? (System.Runtime.InteropServices.Marshal.PtrToStringUni(buf) ?? "") : "";
        }
        catch { return ""; }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }

    static IntPtr CreateMenuObject(IntPtr hwnd, IReadOnlyList<string> items, string? folder, List<IntPtr> pidls)
    {
        var iidSF = IID_IShellFolder;
        var iidCM = IID_IContextMenu;
        IntPtr cmPtr = IntPtr.Zero;
        if (items.Count > 0)
        {
            foreach (var p in items)
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) == 0 && pidl != IntPtr.Zero) pidls.Add(pidl);
            if (pidls.Count == 0) return IntPtr.Zero;
            if (SHBindToParent(pidls[0], iidSF, out var psfPtr, out _) != 0) return IntPtr.Zero;
            var parent = (IShellFolder)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(psfPtr);
            System.Runtime.InteropServices.Marshal.Release(psfPtr);
            var children = pidls.Select(ILFindLastID).ToArray();
            parent.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidCM, IntPtr.Zero, out cmPtr);
        }
        else
        {
            if (string.IsNullOrEmpty(folder)) return IntPtr.Zero;
            if (SHParseDisplayName(folder, IntPtr.Zero, out var fp, 0, out _) != 0 || fp == IntPtr.Zero) return IntPtr.Zero;
            pidls.Add(fp);
            SHGetDesktopFolder(out var deskPtr);
            var desk = (IShellFolder)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(deskPtr);
            System.Runtime.InteropServices.Marshal.Release(deskPtr);
            IShellFolder target = desk;
            if (System.Runtime.InteropServices.Marshal.ReadInt16(fp) != 0)
            {
                desk.BindToObject(fp, IntPtr.Zero, ref iidSF, out var pf);
                target = (IShellFolder)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(pf);
                System.Runtime.InteropServices.Marshal.Release(pf);
            }
            target.CreateViewObject(hwnd, ref iidCM, out cmPtr);
        }
        return cmPtr;
    }

    /// <summary>"윈도 탐색기에서 이 위치 열기"용 항목</summary>
    public static AppItem OpenInExplorerItem(string args) => new("윈도 탐색기에서 이 위치 열기", () => OpenInExplorer(args));

    /// <summary>윈도 기본 탐색기를 직접 실행 (Win+E 가로채기와 무관)</summary>
    public static void OpenInExplorer(string args)
    {
        Log.Trace($"open in explorer: {args}");
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = false }); }
        catch (Exception ex) { Log.Crash("OpenInExplorer", ex); }
    }

    /// <summary>
    /// 마우스 위치에 셸 메뉴를 띄우고 고른 명령을 실행. items가 비면 folder의 빈 곳 메뉴(새로 만들기, 붙여넣기 등).
    /// intercept가 true를 돌려주면 그 명령은 셸 대신 앱이 처리. 고른 명령의 verb를 돌려줌 (취소하면 null).
    /// </summary>
    /// <param name="appItems">셸 메뉴 맨 위에 넣을 앱 전용 항목 (null = 구분선). 고르면 InvokeCommand 대신 Run 실행</param>
    /// <param name="menuFolder">빈 곳 메뉴를 만들 셸 폴더 (홈·내 PC처럼 folder가 null일 때). 없으면 folder</param>
    public static string? Show(IntPtr hwnd, string? folder, IReadOnlyList<string> items, Func<string, bool> intercept, IReadOnlyList<AppItem?>? appItems = null, string? menuFolder = null)
    {
        var pidls = new List<IntPtr>();
        IntPtr cmPtr = IntPtr.Zero, hmenu = IntPtr.Zero;
        bool hasApp = appItems != null && appItems.Any(a => a != null);
        try
        {
            Hook(hwnd);
            try { cmPtr = CreateMenuObject(hwnd, items, menuFolder ?? folder, pidls); }
            catch (Exception ex)
            {
                // 셸 메뉴를 못 만들어도 앱 항목("윈도 탐색기에서 이 위치 열기" 등)만은 띄움
                if (!hasApp) throw;
                Log.Trace($"shell menu object failed: {ex.Message}");
                cmPtr = IntPtr.Zero;
            }
            if (cmPtr == IntPtr.Zero && !hasApp) return null;
            var cm = cmPtr != IntPtr.Zero ? (IContextMenu)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(cmPtr) : null;
            cm2 = cm as IContextMenu2;
            cm3 = cm as IContextMenu3;

            hmenu = CreatePopupMenu();
            bool shift = GetKeyState(0x10) < 0;
            cm?.QueryContextMenu(hmenu, 0, 1, 0x7FFF, CMF_NORMAL | CMF_CANRENAME | (shift ? CMF_EXTENDEDVERBS : 0));
            if (hasApp)
            {
                uint pos = 0;
                for (int i = 0; i < appItems!.Count; i++)
                {
                    var a = appItems[i];
                    if (a == null) InsertMenu(hmenu, pos++, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
                    else InsertMenu(hmenu, pos++, MF_BYPOSITION | MF_STRING | (a.Checked ? MF_CHECKED : 0), (UIntPtr)(uint)(ID_APP_FIRST + i), a.Text);
                }
                if (GetMenuItemCount(hmenu) > pos) InsertMenu(hmenu, pos, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
            }
            GetCursorPos(out var pt);
            int cmd = TrackPopupMenuEx(hmenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, hwnd, IntPtr.Zero);
            if (cmd <= 0) return null;
            if (hasApp && cmd >= ID_APP_FIRST && cmd < ID_APP_FIRST + appItems!.Count && appItems[cmd - ID_APP_FIRST] is { } picked)
            {
                Log.Trace($"shell menu app item: {picked.Text}");
                try { picked.Run(); } catch (Exception ex) { Log.Crash("MenuAppItem", ex); }
                return AppVerb;
            }
            if (cm == null) return null;

            uint id = (uint)(cmd - 1);
            var verb = GetVerb(cm, id);
            Log.Trace($"shell menu: cmd={id} verb='{verb}' items={items.Count}");
            if (intercept(verb)) return verb;

            var ci = new CMINVOKECOMMANDINFOEX
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE | (shift ? CMIC_MASK_SHIFT_DOWN : 0) | (GetKeyState(0x11) < 0 ? CMIC_MASK_CONTROL_DOWN : 0),
                hwnd = hwnd,
                lpVerb = (IntPtr)id,
                lpVerbW = (IntPtr)id,
                lpDirectory = folder,
                lpDirectoryW = folder,
                nShow = 1,
                ptInvoke = pt,
            };
            int hr = cm.InvokeCommand(ref ci);
            if (hr != 0) Log.Trace($"shell menu invoke hr=0x{hr:X8}");
            return verb;
        }
        finally
        {
            cm2 = null; cm3 = null;
            if (hmenu != IntPtr.Zero) DestroyMenu(hmenu);
            if (cmPtr != IntPtr.Zero) System.Runtime.InteropServices.Marshal.Release(cmPtr);
            foreach (var p in pidls) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p);
        }
    }
}
