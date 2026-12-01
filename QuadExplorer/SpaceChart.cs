using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Color = Windows.UI.Color;
using XPath = Microsoft.UI.Xaml.Shapes.Path;

namespace QuadExplorer;

/// <summary>용량 그래프의 한 항목 (폴더면 Kids가 큰 순서로 정렬됨)</summary>
public sealed class SpaceNode
{
    public string Name = "", Path = "";
    public bool IsDir;
    public long Size;
    public int Files;
    public List<SpaceNode>? Kids;
    public SpaceNode? Parent;
}

/// <summary>폴더 용량 읽기. 휴대폰 와이파이 폴더(CrossDevice)는 클라우드 자리표시 폴더(리파스 포인트)라 다른 용량 앱은 건너뛰지만,
/// 여기서는 정션·심볼릭 링크만 건너뛰고 자리표시 폴더는 따라 들어감. 파일 크기만 읽으므로 휴대폰에서 내려받지 않음.</summary>
public static class SpaceScan
{
    public static SpaceNode Run(string root, CancellationToken ct, Action<int, long> progress)
    {
        var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        var top = new SpaceNode { Name = SpaceWindow.NameOf(root), Path = root, IsDir = true };
        int files = 0; long bytes = 0;
        var sw = Stopwatch.StartNew();
        long last = 0;

        void Walk(SpaceNode n)
        {
            ct.ThrowIfCancellationRequested();
            var kids = new List<SpaceNode>();
            try
            {
                foreach (var fsi in new DirectoryInfo(n.Path).EnumerateFileSystemInfos("*", opt))
                {
                    if (fsi is DirectoryInfo di)
                    {
                        bool link = false;
                        if ((di.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
                            try { link = di.LinkTarget != null; } catch { link = true; }
                        if (link) continue;   // 정션·심볼릭 링크 (같은 공간을 두 번 세지 않게)
                        kids.Add(new SpaceNode { Name = di.Name, Path = di.FullName, IsDir = true, Parent = n });
                    }
                    else if (fsi is FileInfo fi)
                    {
                        long len = 0;
                        try { len = fi.Length; } catch { }
                        kids.Add(new SpaceNode { Name = fi.Name, Path = fi.FullName, Size = len, Files = 1, Parent = n });
                        files++; bytes += len;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Trace($"space scan skip {n.Path}: {ex.Message}"); }
            n.Kids = kids;
            foreach (var c in kids)
                if (c.IsDir) Walk(c);
            long s = 0; int f = 0;
            foreach (var c in kids) { s += c.Size; f += c.Files; }
            n.Size = s; n.Files = f;
            kids.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (sw.ElapsedMilliseconds - last > 150) { last = sw.ElapsedMilliseconds; progress(files, bytes); }
        }

        Walk(top);
        progress(files, bytes);
        return top;
    }
}

/// <summary>휴대폰 와이파이 폴더(%USERPROFILE%\CrossDevice\기기\storage\…) 경로를 같은 휴대폰의 USB(MTP) 셸 경로로 바꿈.
/// storage 바로 아래 XXXX-XXXX 폴더는 SD 카드, 나머지는 내장 메모리. 셸 COM이라 Sta에서.</summary>
public static class PhoneUsb
{
    public static bool IsCrossDevice(string p) => p.Contains(@"\CrossDevice\", StringComparison.OrdinalIgnoreCase);

    static readonly System.Text.RegularExpressions.Regex SdName = new(@"^[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}$");
    static readonly System.Text.RegularExpressions.Regex DupSuffix = new(@"\s\(\d+\)$");

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern int SHGetIDListFromObject([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] object o, out IntPtr pidl);

    /// <summary>찾은 것만 돌려줌 (CrossDevice 경로 → MTP 항목의 PIDL; MTP 경로 문자열은 다시 파싱이 안 돼서 PIDL로). 받은 쪽이 FileOps.Free로 해제.</summary>
    public static Task<Dictionary<string, IntPtr>> Map(IReadOnlyList<string> paths) => Sta.Run(() =>
    {
        var res = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        var listings = new Dictionary<string, Dictionary<string, dynamic>>(StringComparer.OrdinalIgnoreCase);
        dynamic shell = Pins.NewShell();

        Dictionary<string, dynamic> Children(object folderObj)
        {
            dynamic folderItem = folderObj;
            string key = folderItem.Path;
            if (listings.TryGetValue(key, out var d)) return d;
            d = new Dictionary<string, dynamic>(StringComparer.OrdinalIgnoreCase);
            dynamic? f = folderItem.GetFolder;
            if (f != null)
            {
                dynamic items = f.Items();
                int n = items.Count;
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        dynamic it = items.Item(i);
                        string name = "";
                        try { name = Convert.ToString((object)it.ExtendedProperty("System.FileName")) ?? ""; } catch { }
                        if (name.Length == 0) name = it.Name;
                        d[name] = it;
                    }
                    catch { }
                }
            }
            listings[key] = d;
            return d;
        }

        // 내 PC 아래 기기
        var devices = new List<dynamic>();
        try
        {
            dynamic items = shell.NameSpace(17).Items();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic it = items.Item(i);
                if (!(bool)it.IsFileSystem && (bool)it.IsFolder && ShellNs.Is((string)it.Path)) devices.Add(it);
            }
        }
        catch (Exception ex) { Log.Trace("phone usb devices: " + ex.Message); }
        if (devices.Count == 0) return res;

        foreach (var p in paths)
        {
            try
            {
                int k = p.IndexOf(@"\CrossDevice\", StringComparison.OrdinalIgnoreCase);
                if (k < 0) continue;
                var parts = p[(k + 13)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 || !parts[1].Equals("storage", StringComparison.OrdinalIgnoreCase)) continue;
                var devName = DupSuffix.Replace(parts[0], "");
                dynamic? dev = devices.FirstOrDefault(d => string.Equals((string)d.Name, devName, StringComparison.OrdinalIgnoreCase))
                               ?? (devices.Count == 1 ? devices[0] : null);
                if (dev == null) continue;
                var storages = Children((object)dev).Values.ToList();
                int start = 2;
                dynamic? cur;
                if (SdName.IsMatch(parts[2]))
                {
                    cur = storages.FirstOrDefault(s => !((string)s.Path).Contains("SID-{10001", StringComparison.OrdinalIgnoreCase));
                    start = 3;
                }
                else cur = storages.FirstOrDefault(s => ((string)s.Path).Contains("SID-{10001", StringComparison.OrdinalIgnoreCase)) ?? storages.FirstOrDefault();
                for (int i = start; cur != null && i < parts.Length; i++)
                    cur = Children((object)cur).TryGetValue(parts[i], out var next) ? next : null;
                object? found = cur;
                if (found != null && start < parts.Length)
                {
                    int hr = SHGetIDListFromObject(found, out IntPtr pidl);
                    if (hr == 0 && pidl != IntPtr.Zero) res[p] = pidl;
                }
            }
            catch (Exception ex) { Log.Trace($"phone usb map {p}: {ex.Message}"); }
        }
        return res;
    });
}

/// <summary>폴더 용량을 원형(선버스트) 그래프로: 가운데가 지금 폴더, 바깥 고리로 갈수록 하위 폴더(3단계).
/// 조각을 누르면 그 폴더로 들어가고 가운데를 누르면 위로. 오른쪽 목록에서 골라 휴지통으로 삭제·칸에서 보기.</summary>
public sealed class SpaceWindow : Window
{
    const double R0 = 92, RingW = 64;
    const int Depth = 3;
    const double Dim = 2 * (R0 + RingW * Depth) + 6, C = Dim / 2;
    /// <summary>이보다 좁은 조각(도)은 "작은 항목"으로 묶음</summary>
    const double MinSweep = 0.9;

    static readonly uint[] PaletteHex = { 0xFF4E79A7, 0xFFF28E2B, 0xFFE15759, 0xFF76B7B2, 0xFF59A14F, 0xFFEDC948, 0xFFB07AA1, 0xFFFF9DA7, 0xFF9C755F, 0xFF5DA5DA };
    static Color Hex(uint v) => ColorHelper.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    static readonly Color Gray = Hex(0xFF9A9A9A);

    string rootPath;
    readonly PaneControl? pane;
    readonly CancellationTokenSource cts = new();
    SpaceNode? root, cur;
    bool bigMode;
    readonly Dictionary<SpaceNode, XPath> sliceOf = new();
    readonly Dictionary<SpaceNode, Color> colorOf = new();

    readonly Grid rootGrid = new();
    StackPanel? centerPanel;
    readonly Canvas chart = new() { Width = Dim, Height = Dim };
    readonly TextBlock centerName = new() { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock centerSize = new() { FontSize = 20, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock centerSub = new() { FontSize = 12, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock hoverText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 6, 16, 10), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    readonly TextBlock pathText = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 8, 0) };
    readonly TextBlock statusText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 4, 12, 8) };
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Extended };
    readonly ToggleButton bigBtn = new() { Content = "큰 파일 순", FontSize = 12, Padding = new Thickness(10, 3, 10, 4) };
    readonly TextBlock listHead = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Button upBtn = new() { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8, 5, 8, 5) };
    readonly Button openBtn = new() { Content = "칸에서 보기", FontSize = 12 };
    readonly Button delBtn = new() { Content = "휴지통으로 삭제", FontSize = 12 };

    public static string NameOf(string p)
    {
        var t = p.TrimEnd('\\');
        if (t.Length == 2 && t[1] == ':') return t;
        var n = System.IO.Path.GetFileName(t);
        return string.IsNullOrEmpty(n) ? p : n;
    }

    /// <summary>폴더 경로로 열기 (파일 시스템 폴더만)</summary>
    public static void Open(string folder, PaneControl? pane)
    {
        Log.Trace($"space chart open {folder}");
        try { new SpaceWindow(folder, pane).Activate(); }
        catch (Exception ex) { Log.Crash("SpaceWindow", ex); }
    }

    SpaceWindow(string folder, PaneControl? pane)
    {
        rootPath = folder;
        this.pane = pane;
        Title = "용량 그래프 - " + NameOf(folder);
        try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico")); } catch { }
        try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1350, 900)); } catch { }
        BuildUI();
        Content = rootGrid;
        Closed += (s, e) => cts.Cancel();
        _ = Scan();
    }

    // ================= 화면 =================
    void BuildUI()
    {
        rootGrid.RequestedTheme = Theme.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        rootGrid.Background = Theme.WindowBg;
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(460) });

        // 위: 위로 + 경로 + 새로 고침
        var bar = new Grid { Padding = new Thickness(10, 8, 10, 8), Background = Theme.PaneBg, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ToolTipService.SetToolTip(upBtn, "위로 (Backspace)");
        upBtn.Click += (s, e) => GoUp();
        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8, 5, 8, 5) };
        ToolTipService.SetToolTip(refresh, "다시 읽기");
        refresh.Click += (s, e) => _ = Scan();
        bar.Children.Add(upBtn);
        Grid.SetColumn(pathText, 1); bar.Children.Add(pathText);
        Grid.SetColumn(refresh, 2); bar.Children.Add(refresh);
        Grid.SetColumnSpan(bar, 2);
        rootGrid.Children.Add(bar);

        // 왼쪽: 그래프
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var vb = new Viewbox { Child = chart, Margin = new Thickness(16), Stretch = Stretch.Uniform };
        left.Children.Add(vb);
        Grid.SetRow(hoverText, 1); left.Children.Add(hoverText);
        statusText.Foreground = Theme.Muted;
        Grid.SetRow(statusText, 2); left.Children.Add(statusText);
        Grid.SetRow(left, 1);
        rootGrid.Children.Add(left);

        // 오른쪽: 목록
        var right = new Grid { Background = Theme.PaneBg, BorderBrush = Theme.Line, BorderThickness = new Thickness(1, 0, 0, 0) };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new Grid { Padding = new Thickness(12, 8, 12, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(listHead);
        ToolTipService.SetToolTip(bigBtn, "이 폴더 아래의 모든 파일을 큰 순서로");
        bigBtn.Click += (s, e) => { bigMode = bigBtn.IsChecked == true; FillList(); };
        Grid.SetColumn(bigBtn, 1); head.Children.Add(bigBtn);
        right.Children.Add(head);
        list.SelectionChanged += (s, e) => { UpdateButtons(); HighlightSelected(); };
        list.DoubleTapped += (s, e) => { if (Picked().FirstOrDefault() is { } n) { if (n.IsDir) SetCur(n); else Reveal(n); } };
        list.KeyDown += (s, e) => { if (e.Key == Windows.System.VirtualKey.Delete) { e.Handled = true; _ = DeletePicked(); } };
        Grid.SetRow(list, 1); right.Children.Add(list);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(12, 8, 12, 10), HorizontalAlignment = HorizontalAlignment.Right };
        ToolTipService.SetToolTip(openBtn, "고른 항목(없으면 지금 폴더)을 쿼드 탐색기 칸에서 열기");
        ToolTipService.SetToolTip(delBtn, "고른 항목을 휴지통으로 (Delete)");
        openBtn.Click += (s, e) => { var p = Picked(); Reveal(p.Count > 0 ? p[0] : cur); };
        delBtn.Click += (s, e) => _ = DeletePicked();
        btns.Children.Add(openBtn); btns.Children.Add(delBtn);
        Grid.SetRow(btns, 2); right.Children.Add(btns);
        Grid.SetRow(right, 1); Grid.SetColumn(right, 1);
        rootGrid.Children.Add(right);

        rootGrid.KeyDown += (s, e) => { if (e.Key == Windows.System.VirtualKey.Back) { e.Handled = true; GoUp(); } };
        pathText.Text = rootPath;
        if (PhoneUsb.IsCrossDevice(rootPath))
        {
            delBtn.Content = "휴대폰에서 삭제 (USB)";
            ToolTipService.SetToolTip(delBtn, "USB로 연결된 휴대폰에서 영구 삭제 (탐색기와 같은 방식, Delete)");
        }
        UpdateButtons();
    }

    // ================= 읽기 =================
    /// <param name="selectPath">다 읽은 뒤 목록에서 선택할 항목 (위로 갔을 때 방금 있던 폴더)</param>
    async Task Scan(string? selectPath = null)
    {
        var ct = cts.Token;
        var dq = DispatcherQueue;
        statusText.Text = "읽는 중…";
        hoverText.Text = "";
        list.Items.Clear();
        chart.Children.Clear();
        var sw = Stopwatch.StartNew();
        SpaceNode? r = null;
        try
        {
            r = await Task.Factory.StartNew(() => SpaceScan.Run(rootPath, ct, (f, b) =>
                dq.TryEnqueue(() => statusText.Text = $"읽는 중… 파일 {f:N0}개, {Places.Human(b)}")), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Crash("SpaceScan", ex); statusText.Text = "읽지 못했어요: " + ex.Message; return; }
        Log.Trace($"space chart scanned {rootPath}: {r.Files} files {r.Size} bytes in {sw.ElapsedMilliseconds}ms");
        root = r;
        string note = "";
        if (rootPath.Contains(@"\CrossDevice\", StringComparison.OrdinalIgnoreCase))
            note = "  ·  휴대폰: 앱·앱 데이터·시스템 공간은 안드로이드가 PC에 보여 주지 않아 빠져 있어요. 삭제는 USB로 연결된 휴대폰에서 영구 삭제해요.";
        else if (Places.IsDriveRoot(rootPath))
        {
            try
            {
                var d = new DriveInfo(rootPath);
                long used = d.TotalSize - d.TotalFreeSpace;
                if (used > r.Size) note = $"  ·  드라이브 사용 {Places.Human(used)} 중 {Places.Human(used - r.Size)}는 시스템·권한 없는 폴더라 못 읽었어요.";
            }
            catch { }
        }
        statusText.Text = $"파일 {r.Files:N0}개 · {Places.Human(r.Size)} · {sw.Elapsed.TotalSeconds:0.0}초{note}";
        // 다시 읽기면 보던 폴더를 유지
        var keep = cur?.Path;
        cur = null;
        SetCur(keep != null ? Find(r, keep) ?? r : r);
        if (selectPath != null && Find(r, selectPath) is { } sel) SelectInList(sel);
    }

    static SpaceNode? Find(SpaceNode n, string path)
    {
        if (Places.Same(n.Path, path)) return n;
        if (n.Kids == null) return null;
        foreach (var k in n.Kids)
            if (k.IsDir && (path + "\\").StartsWith(k.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return Find(k, path);
        return null;
    }

    void SetCur(SpaceNode n)
    {
        if (!n.IsDir) n = n.Parent ?? n;
        cur = n;
        var parts = new List<string>();
        for (var x = n; x != null; x = x.Parent) parts.Add(x.Name);
        parts.Reverse();
        // 주소줄: 전체 경로 (처음 연 폴더 이름만 보이면 위로 갈 수 있는지 알 수 없음)
        pathText.Text = n.Path.TrimEnd('\\').Replace("\\", "  ›  ");
        Draw();
        FillList();
        UpdateButtons();
    }

    /// <summary>위로. 처음 연 폴더보다 위로 가면 그 위 폴더를 새로 읽음 (드라이브 루트까지)</summary>
    void GoUp()
    {
        if (cur?.Parent is { } p) { SetCur(p); return; }
        var up = RootParent();
        if (up == null) return;
        Log.Trace($"space chart up to {up}");
        var from = rootPath;
        rootPath = up;
        Title = "용량 그래프 - " + NameOf(up);
        cur = null;
        _ = Scan(from);
    }

    string? RootParent()
    {
        try { return Directory.GetParent(rootPath.TrimEnd('\\'))?.FullName; } catch { return null; }
    }

    // ================= 그래프 =================
    static Point P(double r, double deg)
    {
        var t = (deg - 90) * Math.PI / 180;
        return new Point(C + r * Math.Cos(t), C + r * Math.Sin(t));
    }

    static Geometry Arc(double r1, double r2, double a, double s)
    {
        s = Math.Min(s, 359.98);
        bool large = s > 180;
        var fig = new PathFigure { StartPoint = P(r2, a), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new ArcSegment { Point = P(r2, a + s), Size = new Size(r2, r2), IsLargeArc = large, SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new LineSegment { Point = P(r1, a + s) });
        fig.Segments.Add(new ArcSegment { Point = P(r1, a), Size = new Size(r1, r1), IsLargeArc = large, SweepDirection = SweepDirection.Counterclockwise });
        var g = new PathGeometry();
        g.Figures.Add(fig);
        return g;
    }

    static Color Mix(Color a, Color b, double t) =>
        ColorHelper.FromArgb(255, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color Shade(Color c, int depth, bool file)
    {
        var bg = Theme.IsDark ? ColorHelper.FromArgb(255, 0x22, 0x22, 0x22) : Colors.White;
        return Mix(c, bg, Math.Min((depth - 1) * 0.2 + (file ? 0.38 : 0), 0.8));
    }

    void Draw()
    {
        chart.Children.Clear();
        sliceOf.Clear();
        colorOf.Clear();
        if (cur == null) return;
        var center = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * R0 - 4, Height = 2 * R0 - 4, Fill = Theme.PaneBg, Stroke = Theme.Line, StrokeThickness = 1 };
        Canvas.SetLeft(center, C - R0 + 2); Canvas.SetTop(center, C - R0 + 2);
        center.Tapped += (s, e) => GoUp();
        center.PointerEntered += (s, e) => hoverText.Text = cur.Parent != null ? "가운데를 누르면 위 폴더로" : "";
        chart.Children.Add(center);
        DrawKids(cur, 0, 360, 1, null);

        centerName.Text = cur.Name;
        centerSize.Text = Places.Human(cur.Size);
        centerSub.Text = $"파일 {cur.Files:N0}개";
        centerSub.Foreground = Theme.Muted;
        // 가운데 글자 묶음은 한 번만 만들고 다시 붙임 (같은 TextBlock을 새 패널에 넣으면 "이미 부모가 있음" 오류)
        if (centerPanel == null)
        {
            centerPanel = new StackPanel { Width = 2 * R0 - 24, IsHitTestVisible = false, Spacing = 2 };
            centerName.MaxWidth = centerPanel.Width;
            centerPanel.Children.Add(centerName); centerPanel.Children.Add(centerSize); centerPanel.Children.Add(centerSub);
            Canvas.SetLeft(centerPanel, C - centerPanel.Width / 2); Canvas.SetTop(centerPanel, C - 36);
        }
        chart.Children.Add(centerPanel);
        if (cur.Size == 0) hoverText.Text = "이 폴더에는 용량을 차지하는 파일이 없어요.";
        HighlightSelected();
    }

    void DrawKids(SpaceNode n, double a0, double sweep, int depth, Color? baseColor)
    {
        if (depth > Depth || n.Kids == null || n.Size <= 0) return;
        double a = a0, small = 0;
        int smallCount = 0, i = 0;
        long smallBytes = 0;
        foreach (var k in n.Kids)
        {
            if (k.Size <= 0) continue;
            double s = sweep * k.Size / n.Size;
            if (s < MinSweep) { small += s; smallCount++; smallBytes += k.Size; continue; }
            var col = baseColor ?? Hex(PaletteHex[i % PaletteHex.Length]);
            if (depth == 1) colorOf[k] = col;
            AddSlice(k, null, a, s, depth, Shade(col, depth, !k.IsDir));
            if (k.IsDir) DrawKids(k, a, s, depth + 1, col);
            a += s; i++;
        }
        if (small > 0.05)
            AddSlice(null, $"작은 항목 {smallCount:N0}개 · {Places.Human(smallBytes)}", a, small, depth, Shade(Gray, depth, true));
    }

    void AddSlice(SpaceNode? node, string? label, double a, double s, int depth, Color fill)
    {
        double r1 = R0 + (depth - 1) * RingW + 1.5, r2 = R0 + depth * RingW;
        var path = new XPath { Data = Arc(r1, r2, a, s), Fill = new SolidColorBrush(fill), Stroke = Theme.WindowBg, StrokeThickness = 1 };
        if (node != null) sliceOf[node] = path;
        path.PointerEntered += (sn, e) =>
        {
            path.Opacity = 0.72;
            hoverText.Text = node == null ? label ?? "" : Describe(node);
        };
        path.PointerExited += (sn, e) => path.Opacity = 1;
        if (node != null)
        {
            path.Tapped += (sn, e) =>
            {
                if (node.IsDir) SetCur(node);
                else { SetCur(node.Parent!); SelectInList(node); }
            };
            path.RightTapped += (sn, e) => { e.Handled = true; NodeMenu(node).ShowAt(path, e.GetPosition(path)); };
        }
        chart.Children.Add(path);
    }

    string Describe(SpaceNode n)
    {
        var rel = cur != null && n.Path.Length > cur.Path.TrimEnd('\\').Length + 1 ? n.Path[(cur.Path.TrimEnd('\\').Length + 1)..] : n.Name;
        var pct = cur != null && cur.Size > 0 ? (double)n.Size / cur.Size : 0;
        return n.IsDir ? $"{rel}  —  {Places.Human(n.Size)} ({pct:P1}) · 파일 {n.Files:N0}개" : $"{rel}  —  {Places.Human(n.Size)} ({pct:P1})";
    }

    MenuFlyout NodeMenu(SpaceNode n)
    {
        var m = new MenuFlyout();
        void Add(string text, string glyph, Action run) { var it = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } }; it.Click += (s, e) => run(); m.Items.Add(it); }
        if (n.IsDir) Add("이 폴더로 들어가기", "", () => SetCur(n));
        Add("칸에서 보기", "", () => Reveal(n));
        Add(PhoneUsb.IsCrossDevice(rootPath) ? "휴대폰에서 삭제 (USB)" : "휴지통으로 삭제", "", () => _ = Delete(new List<SpaceNode> { n }));
        return m;
    }

    void HighlightSelected()
    {
        foreach (var p in sliceOf.Values) { p.StrokeThickness = 1; p.Stroke = Theme.WindowBg; }
        var fg = new SolidColorBrush(Theme.IsDark ? Colors.White : Colors.Black);
        foreach (var n in Picked())
            if (sliceOf.TryGetValue(n, out var p)) { p.Stroke = fg; p.StrokeThickness = 2.5; }
    }

    // ================= 목록 =================
    void FillList()
    {
        list.Items.Clear();
        if (cur == null) return;
        if (!bigMode)
        {
            listHead.Text = $"이 폴더 안 ({cur.Kids?.Count ?? 0:N0}개)";
            foreach (var k in cur.Kids ?? new())
                list.Items.Add(Row(k, colorOf.TryGetValue(k, out var c) ? c : Gray, null));
        }
        else
        {
            var all = new List<SpaceNode>();
            void Collect(SpaceNode n) { if (n.Kids == null) return; foreach (var k in n.Kids) { if (k.IsDir) Collect(k); else all.Add(k); } }
            Collect(cur);
            all.Sort((a, b) => b.Size.CompareTo(a.Size));
            listHead.Text = $"큰 파일 ({Math.Min(all.Count, 300):N0} / {all.Count:N0}개)";
            var basePath = cur.Path.TrimEnd('\\');
            foreach (var f in all.Take(300))
            {
                var loc = f.Parent?.Path ?? "";
                loc = loc.Length > basePath.Length ? loc[(basePath.Length + 1)..] : "";
                list.Items.Add(Row(f, TopColor(f), loc));
            }
        }
    }

    Color TopColor(SpaceNode n)
    {
        for (var x = n; x != null; x = x.Parent)
            if (x.Parent == cur) return colorOf.TryGetValue(x, out var c) ? c : Gray;
        return Gray;
    }

    FrameworkElement Row(SpaceNode k, Color col, string? sub)
    {
        double ratio = cur != null && cur.Size > 0 ? (double)k.Size / cur.Size : 0;
        var g = new Grid { Tag = k, Padding = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var icon = new FontIcon { Glyph = k.IsDir ? "" : "", FontSize = 14, Foreground = new SolidColorBrush(Shade(col, 1, !k.IsDir)), VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(icon);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
        names.Children.Add(new TextBlock { Text = k.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        var subText = sub ?? (k.IsDir ? $"파일 {k.Files:N0}개" : "");
        if (subText.Length > 0) names.Children.Add(new TextBlock { Text = subText, FontSize = 11, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
        ToolTipService.SetToolTip(names, k.Path);
        Grid.SetColumn(names, 1); g.Children.Add(names);
        var size = new TextBlock { Text = Places.Human(k.Size), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(size, 2); g.Children.Add(size);
        var pct = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        pct.Children.Add(new TextBlock { Text = ratio.ToString("P0"), FontSize = 11, Foreground = Theme.Muted });
        var track = new Grid { Width = 56, Height = 4, Background = Theme.BarTrack, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2) };
        track.Children.Add(new Border { Width = Math.Max(56 * ratio, ratio > 0 ? 1 : 0), HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(col), CornerRadius = new CornerRadius(2) });
        pct.Children.Add(track);
        Grid.SetColumn(pct, 3); g.Children.Add(pct);
        g.RightTapped += (s, e) => { e.Handled = true; if (!list.SelectedItems.Contains(g)) list.SelectedItem = g; NodeMenu(k).ShowAt(g, e.GetPosition(g)); };
        return g;
    }

    List<SpaceNode> Picked() => list.SelectedItems.OfType<FrameworkElement>().Select(x => x.Tag).OfType<SpaceNode>().ToList();

    void SelectInList(SpaceNode n)
    {
        var row = list.Items.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag == n);
        if (row == null) return;
        list.SelectedItem = row;
        list.ScrollIntoView(row);
    }

    void UpdateButtons()
    {
        upBtn.IsEnabled = cur?.Parent != null || cur != null && RootParent() != null;
        delBtn.IsEnabled = list.SelectedItems.Count > 0;
        openBtn.IsEnabled = cur != null;
    }

    // ================= 동작 =================
    void Reveal(SpaceNode? n)
    {
        if (n == null) return;
        if (pane == null) { ShellMenu.OpenInExplorer(n.IsDir ? "\"" + n.Path + "\"" : "/select,\"" + n.Path + "\""); return; }
        if (n.IsDir) pane.Reveal(n.Path, null);
        else pane.Reveal(n.Parent?.Path ?? System.IO.Path.GetDirectoryName(n.Path) ?? n.Path, n.Name);
        App.Main?.Activate();
    }

    Task DeletePicked() => Delete(Picked());

    async Task Delete(List<SpaceNode> nodes)
    {
        nodes = nodes.Where(n => n.Parent != null).ToList();
        if (nodes.Count == 0) return;
        Log.Trace($"space chart delete {nodes.Count}");
        // 휴대폰 와이파이 폴더(CrossDevice)는 휴대폰 연결이 삭제를 거부하는 일이 많음 → USB로 연결돼 있으면 같은 파일을 USB(MTP) 경로로 지움 (탐색기와 같은 방식, 휴지통 없이 영구 삭제)
        Dictionary<string, IntPtr>? usb = null;
        if (PhoneUsb.IsCrossDevice(rootPath))
        {
            statusText.Text = "USB로 연결된 휴대폰에서 찾는 중…";
            usb = await PhoneUsb.Map(nodes.Select(n => n.Path).ToList());
            Log.Trace($"space chart delete via usb: {usb.Count}/{nodes.Count} mapped");
            if (usb.Count == 0)
            {
                statusText.Text = "USB로 연결된 휴대폰에서 이 항목을 찾지 못했어요. 휴대폰을 USB로 연결하고 '파일 전송' 모드인지 확인하세요.";
                return;
            }
            nodes = nodes.Where(n => usb.ContainsKey(n.Path)).ToList();
        }
        try
        {
            if (usb != null) await FileOps.DeleteIdLists(nodes.Select(n => usb[n.Path]).ToList());
            else await FileOps.Delete(nodes.Select(n => n.Path).ToList(), false);
        }
        catch (Exception ex) { Log.Crash("SpaceDelete", ex); statusText.Text = "삭제하지 못했어요: " + ex.Message; }
        finally { if (usb != null) FileOps.Free(usb.Values); }
        // 실제로 없어진 것만 그래프에서 뺌 (취소·일부 실패 대비)
        HashSet<string>? stillOnPhone = null;
        if (usb != null)
        {
            var again = await PhoneUsb.Map(nodes.Select(n => n.Path).ToList());
            stillOnPhone = new HashSet<string>(again.Keys, StringComparer.OrdinalIgnoreCase);
            FileOps.Free(again.Values);
        }
        int gone = 0; long freed = 0;
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            bool exists = stillOnPhone != null ? stillOnPhone.Contains(n.Path) : n.IsDir ? Directory.Exists(n.Path) : File.Exists(n.Path);
            if (exists) continue;
            gone++; freed += n.Size;
            dirs.Add(n.Parent!.Path);
            n.Parent!.Kids?.Remove(n);
            for (var p = n.Parent; p != null; p = p.Parent) { p.Size -= n.Size; p.Files -= n.Files; }
        }
        if (gone == 0) { if (usb != null) statusText.Text = "지우지 않았어요."; return; }
        statusText.Text = usb != null ? $"USB로 휴대폰에서 {gone}개 항목을 지웠어요 ({Places.Human(freed)})." : $"{gone}개 항목을 휴지통으로 옮겼어요 ({Places.Human(freed)}).";
        if (cur != null) SetCur(cur);
        App.Main?.RefreshFolders(dirs);
    }
}
