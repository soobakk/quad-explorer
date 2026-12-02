using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace QuadExplorer;

/// <summary>목록 한 줄. 백그라운드 스레드에서 만들어지므로 브러시는 만들지 않고 UI 스레드에서 Theme 것을 돌려준다.</summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class FileItem : System.ComponentModel.INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public bool IsDrive { get; set; }
    public bool IsDevice { get; set; }
    public DateTime Modified { get; set; }
    public long Size { get; set; } = -1;
    public long DriveFree { get; set; } = -1;
    public long DriveTotal { get; set; } = -1;
    public string TypeName { get; set; } = "";

    // 용량 화면: 탐색기 내 PC처럼 사용량 막대 + "전체 중 남은 공간"
    public const double BarWidth = 220;
    public bool HasCapacity => IsDrive && DriveTotal > 0 && DriveFree >= 0;
    public double UsedRatio => HasCapacity ? Math.Clamp(1 - (double)DriveFree / DriveTotal, 0, 1) : 0;
    public double UsedBarWidth => BarWidth * UsedRatio;
    public Visibility BarVis => HasCapacity ? Visibility.Visible : Visibility.Collapsed;
    public Brush BarBrush => UsedRatio >= 0.9 ? Theme.BarFull : Theme.BarNormal;
    public Brush TrackBrush => Theme.BarTrack;
    public string CapacityText => HasCapacity ? $"{Places.Human(DriveTotal)} 중 {Places.Human(DriveFree)} 사용 가능" : TypeName;
    public string UsedText => HasCapacity ? $"사용 {Places.Human(DriveTotal - DriveFree)} ({UsedRatio:P0})" : "";
    /// <summary>검색 결과일 때 들어 있는 폴더 경로</summary>
    public string Location { get; set; } = "";

    public string DateText => Modified == default ? "" : Modified.ToString("yyyy-MM-dd tt h:mm", Places.Ko);
    public string SizeText =>
        IsDrive ? (DriveFree >= 0 ? Places.Human(DriveFree) + " 남음" : "")
        : IsFolder || Size < 0 ? ""
        : Math.Ceiling(Size / 1024.0).ToString("N0", Places.Ko) + "KB";
    public string TypeOrLocation => string.IsNullOrEmpty(Location) ? TypeName : Location;
    public string SubText => string.IsNullOrEmpty(Location) ? TypeName : Location;
    /// <summary>하위 폴더 항목 표시로 모은 결과 (위치 칸을 버튼과 같은 색으로 칠함)</summary>
    public bool InFlat { get; set; }
    public Brush LocBrush => InFlat ? Theme.FlatBrush : Theme.Transparent;
    public string Glyph => IsDevice ? "\uE8EA" : IsDrive ? "\uEDA2" : IsFolder ? "\uE8B7" : "\uE7C3";
    public Brush IconBrush => IsDevice || IsDrive ? Theme.DriveBrush : IsFolder ? Theme.FolderBrush : Theme.FileBrush;

    ImageSource? thumb;
    public ImageSource? Thumb
    {
        get => thumb;
        set { thumb = value; Raise(nameof(Thumb)); Raise(nameof(GlyphOpacity)); }
    }
    public double GlyphOpacity => thumb == null ? 1 : 0;
    public int ThumbPx { get; set; }
    public bool ThumbLoading { get; set; }
    /// <summary>지금 화면에 칸(컨테이너)이 있는지. 스크롤로 지나간 항목은 썸네일을 만들지 않음</summary>
    public bool Realized { get; set; }

    /// <summary>잘라내기 한 항목은 탐색기처럼 아이콘을 흐리게</summary>
    bool isCut;
    public bool IsCut
    {
        get => isCut;
        set { if (isCut == value) return; isCut = value; Raise(nameof(CutOpacity)); }
    }
    public double CutOpacity => isCut ? 0.45 : 1;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
}

public static class Theme
{
    /// <summary>색 구성: "system"(윈도 설정 따라) / "light"(하양) / "warm"(아이보리) / "gray"(회색) / "navy"(남색) / "black"(검정)</summary>
    public static string Scheme = "light";
    /// <summary>테두리 색 사용자 지정 ("#RRGGBB", null이면 기본 색)</summary>
    public static string? FrameColor, PaneBorderColor, ActiveBorderColor;
    /// <summary>하위 폴더 항목 표시 색 ("#RRGGBB", null이면 기본 청록)과 칸 칠 진하기(%). 버튼과 위치 칸이 같은 색</summary>
    public static string? FlatColor;
    public static int FlatOpacity = 30;
    public const string FlatDefault = "#14B8A6";
    /// <summary>폴더 트리 한 줄 높이(px). 28 = 윈도 기본</summary>
    public static int TreeRowHeight = 28;
    public const int TreeRowMin = 16, TreeRowMax = 40;
    /// <summary>같은 브러시 객체의 색만 바꾸므로 설정을 바꾸면 화면에 바로 반영됨</summary>
    public static SolidColorBrush FlatBrush = null!, FlatSolid = null!;
    public static void UpdateFlat()
    {
        var c = ((SolidColorBrush)CustomBrush(FlatColor ?? FlatDefault, B(0xFF14B8A6))).Color;
        FlatSolid ??= new SolidColorBrush();
        FlatBrush ??= new SolidColorBrush();
        FlatSolid.Color = c;
        FlatBrush.Color = ColorHelper.FromArgb((byte)Math.Round(255 * Math.Clamp(FlatOpacity, 0, 100) / 100.0), c.R, c.G, c.B);
    }
    public static readonly string[] Schemes = { "system", "light", "warm", "warmgray-l", "coolgray-l", "gray", "warmgray-d", "coolgray-d", "navy", "black" };
    /// <summary>실제로 그리는 색 구성 ("system"이면 윈도 앱 모드에 따라 light/black)</summary>
    public static string Effective = "light";
    public static bool IsDark => Effective is not ("light" or "warm");
    public static Brush FolderBrush = null!, FileBrush = null!, DriveBrush = null!, Transparent = null!;
    public static Brush WindowBg = null!, PaneBg = null!, Line = null!, FieldBg = null!, Hover = null!, Sel = null!, SelHover = null!, Muted = null!;
    public static Brush BarNormal = null!, BarFull = null!, BarTrack = null!;

    static SolidColorBrush B(uint argb) => new(ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    /// <summary>"#RRGGBB" 이면 그 색, 아니면 fallback</summary>
    public static Brush CustomBrush(string? hex, Brush fallback)
        => hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? B(0xFF000000u | v) : fallback;

    static bool WindowsIsDark()
    {
        try
        {
            var bg = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return bg.R + bg.G + bg.B < 384;
        }
        catch { return false; }
    }

    /// <summary>amt &gt; 0 이면 흰색 쪽으로, &lt; 0 이면 검정 쪽으로 섞음</summary>
    static Brush Shift(Brush b, double amt)
    {
        var c = ((SolidColorBrush)b).Color;
        byte F(byte v) => (byte)Math.Round(amt >= 0 ? v + (255 - v) * amt : v * (1 + amt));
        return new SolidColorBrush(ColorHelper.FromArgb(c.A, F(c.R), F(c.G), F(c.B)));
    }

    public static void Init(string scheme)
    {
        Scheme = Array.IndexOf(Schemes, scheme) >= 0 ? scheme : "light";
        Effective = Scheme == "system" ? (WindowsIsDark() ? "black" : "light") : Scheme;
        FolderBrush = B(0xFFF0B429);
        DriveBrush = B(IsDark ? 0xFFA8B3BF : 0xFF6B7783);
        Transparent = new SolidColorBrush(Colors.Transparent);
        switch (Effective)
        {
            case "black":
                WindowBg = B(0xFF0F0F0F); PaneBg = B(0xFF1A1A1A); Line = B(0xFF2E2E2E); FieldBg = B(0xFF242424);
                Hover = B(0xFF2A2A2A); Sel = B(0xFF1F4E7A); SelHover = B(0xFF26608F); Muted = B(0xFFA0A0A0);
                break;
            case "navy":
                WindowBg = B(0xFF141B26); PaneBg = B(0xFF1B2433); Line = B(0xFF2C3A50); FieldBg = B(0xFF222D3F);
                Hover = B(0xFF26334A); Sel = B(0xFF2B5585); SelHover = B(0xFF33669E); Muted = B(0xFFA3B1C6);
                break;
            case "gray":
                WindowBg = B(0xFF2F2F2F); PaneBg = B(0xFF3B3B3B); Line = B(0xFF4E4E4E); FieldBg = B(0xFF454545);
                Hover = B(0xFF4A4A4A); Sel = B(0xFF2E5F8C); SelHover = B(0xFF3870A3); Muted = B(0xFFB8B8B8);
                break;
            case "warmgray-l": // 웜회색 연하게
                WindowBg = B(0xFF46423D); PaneBg = B(0xFF524D47); Line = B(0xFF68625A); FieldBg = B(0xFF5A554E);
                Hover = B(0xFF615B54); Sel = B(0xFF74644F); SelHover = B(0xFF84725A); Muted = B(0xFFCCC4B8);
                break;
            case "coolgray-l": // 쿨회색 연하게
                WindowBg = B(0xFF3E444B); PaneBg = B(0xFF4A5159); Line = B(0xFF5F6770); FieldBg = B(0xFF525A63);
                Hover = B(0xFF59616B); Sel = B(0xFF3A6894); SelHover = B(0xFF4479AA); Muted = B(0xFFC0C8D2);
                break;
            case "warmgray-d": // 웜회색 진하게
                WindowBg = B(0xFF2E2B27); PaneBg = B(0xFF3A3632); Line = B(0xFF4D4842); FieldBg = B(0xFF433F3A);
                Hover = B(0xFF4A453F); Sel = B(0xFF5E5040); SelHover = B(0xFF6E5E4B); Muted = B(0xFFBDB5AA);
                break;
            case "coolgray-d": // 쿨회색 진하게
                WindowBg = B(0xFF272B30); PaneBg = B(0xFF32373D); Line = B(0xFF454C54); FieldBg = B(0xFF3B4148);
                Hover = B(0xFF424951); Sel = B(0xFF2F5A85); SelHover = B(0xFF386A9C); Muted = B(0xFFAEB6C0);
                break;
            case "warm": // 아이보리: 눈이 덜 부신 밝은 색
                WindowBg = B(0xFFEFEADF); PaneBg = B(0xFFFBF8F1); Line = B(0xFFE0D8C8); FieldBg = B(0xFFF5F1E7);
                Hover = B(0xFFF0E6D2); Sel = B(0xFFE8D7B0); SelHover = B(0xFFDFCA9A); Muted = B(0xFF6A6052);
                break;
            default: // 하양: 윈도 11 탐색기 밝은 테마의 하늘색 선택
                WindowBg = B(0xFFF3F3F3); PaneBg = B(0xFFFFFFFF); Line = B(0xFFE3E3E3); FieldBg = B(0xFFF7F7F7);
                Hover = B(0xFFE5F3FF); Sel = B(0xFFCCE8FF); SelHover = B(0xFFB8DCFA); Muted = B(0xFF5F5F5F);
                break;
        }
        // 바깥 테두리(창 바탕·선)는 진하게, 안쪽 큰 칸은 살짝 밝게
        WindowBg = Shift(WindowBg, IsDark ? -0.30 : -0.07);
        PaneBg = Shift(PaneBg, IsDark ? 0.07 : 0.5);
        FieldBg = Shift(FieldBg, IsDark ? 0.05 : 0.3);
        Line = Shift(Line, IsDark ? 0.22 : -0.22);
        FileBrush = Muted;
        // 탐색기 드라이브 막대: 파랑 고정(윈도 강조색이 빨강 계열이면 90% 경고색과 구분이 안 돼서), 90% 넘게 차면 빨강
        // 바탕 줄(남은 공간)은 칸 배경과 확실히 구분되게
        BarNormal = B(IsDark ? 0xFF4CC2FF : 0xFF0078D4);
        BarFull = B(0xFFE81123);
        BarTrack = B(IsDark ? 0xFF6E6E6E : 0xFFD6D6D6);
        ApplyTo(Application.Current.Resources);
    }

    /// <summary>목록·아이콘·트리의 마우스 오버/선택 색을 덮어씀 (가볍게 꾸미기 리소스 키)</summary>
    public static void ApplyTo(ResourceDictionary rd)
    {
        foreach (var kind in new[] { "ListViewItem", "GridViewItem", "TreeViewItem" })
        {
            rd[kind + "BackgroundPointerOver"] = Hover;
            rd[kind + "BackgroundPressed"] = Hover;
            rd[kind + "BackgroundSelected"] = Sel;
            rd[kind + "BackgroundSelectedPointerOver"] = SelHover;
            rd[kind + "BackgroundSelectedPressed"] = SelHover;
        }
    }

    public static Brush Res(string key)
    {
        switch (key)
        {
            case "LayerFillColorDefaultBrush": return PaneBg;
            case "CardStrokeColorDefaultBrush":
            case "ControlStrokeColorDefaultBrush":
            case "DividerStrokeColorDefaultBrush": return Line;
            case "ControlFillColorDefaultBrush": return FieldBg;
            case "TextFillColorSecondaryBrush": return Muted;
        }
        try { if (Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b) return b; } catch { }
        return new SolidColorBrush(Colors.Gray);
    }
}

public static class Places
{
    public const string Home = "::home", PC = "::pc";
    /// <summary>내 PC 화면의 이름 (드라이브별 남은 공간을 보는 곳)</summary>
    public const string PcName = "용량";
    public static readonly CultureInfo Ko = new("ko-KR");
    public static readonly string User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static readonly (string Name, string Path)[] Known =
    {
        ("바탕 화면", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
        ("다운로드", System.IO.Path.Combine(User, "Downloads")),
        ("문서", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        ("사진", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
        ("동영상", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
        ("음악", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
    };

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
    public static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);

    public static bool IsUnc(string p) => p.StartsWith(@"\\");
    public static bool IsDriveRoot(string p) => p.Length is 2 or 3 && p[1] == ':';
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static string Human(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int k = 0;
        while (v >= 1024 && k < u.Length - 1) { v /= 1024; k++; }
        return (v < 100 ? v.ToString("0.#", Ko) : v.ToString("0", Ko)) + u[k];
    }

    public static string Normalize(string raw)
    {
        var p = (raw ?? "").Trim().Trim('"');
        if (p.Length == 0 || p == PcName || p == "내 PC" || p.Equals("this pc", StringComparison.OrdinalIgnoreCase)) return PC;
        if (p == "홈" || p.Equals("home", StringComparison.OrdinalIgnoreCase)) return Home;
        foreach (var k in Known) if (p == k.Name) return k.Path;
        p = p.Replace('/', '\\');
        if (p.StartsWith("~")) p = User + p.Substring(1);
        if (p.Length == 2 && p[1] == ':') p += "\\";
        if (!IsUnc(p)) { try { p = System.IO.Path.GetFullPath(p); } catch { } }
        if (!IsDriveRoot(p)) p = p.TrimEnd('\\');
        if (IsDriveRoot(p)) p = char.ToUpperInvariant(p[0]) + ":\\";
        return p;
    }

    static readonly Dictionary<string, string> labelCache = new(StringComparer.OrdinalIgnoreCase);
    public static string DriveLabel(string root)
    {
        if (labelCache.TryGetValue(root, out var c)) return c;
        string letter = root.Substring(0, 2);
        string label;
        try
        {
            var di = new DriveInfo(root);
            if (di.DriveType == DriveType.Network) label = $"네트워크 드라이브 ({letter})";
            else if (di.DriveType is DriveType.CDRom or DriveType.Removable && !di.IsReady) label = $"{(di.DriveType == DriveType.CDRom ? "DVD 드라이브" : "USB 드라이브")} ({letter})";
            else
            {
                var v = di.VolumeLabel;
                label = $"{(string.IsNullOrWhiteSpace(v) ? (di.DriveType == DriveType.Fixed ? "로컬 디스크" : "드라이브") : v)} ({letter})";
            }
        }
        catch { label = $"드라이브 ({letter})"; }
        labelCache[root] = label;
        return label;
    }

    public static string Display(string p)
    {
        if (p == Home) return "홈";
        if (p == PC) return PcName;
        if (ShellNs.Is(p)) return ShellNs.Name(p);
        { var nr = NavRoots().FirstOrDefault(r => Same(r.Path, p)); if (nr != null) return nr.Name; }
        foreach (var k in Known) if (Same(k.Path, p)) return k.Name;
        if (IsDriveRoot(p)) return DriveLabel(p);
        if (IsUnc(p))
        {
            var parts = p.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 2) return parts.Length == 2 ? $"{parts[1]} (\\\\{parts[0]})" : p;
        }
        var n = System.IO.Path.GetFileName(p.TrimEnd('\\'));
        return string.IsNullOrEmpty(n) ? p : n;
    }

    public static string? Parent(string p)
    {
        if (p == Home || p == PC) return null;
        if (ShellNs.Is(p)) return ShellNs.Parent(p);
        if (NavRoots().Any(r => Same(r.Path, p))) return PC;
        if (IsDriveRoot(p)) return PC;
        if (IsUnc(p))
        {
            var parts = p.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 2) return null;
        }
        try { return Directory.GetParent(p.TrimEnd('\\'))?.FullName; } catch { return null; }
    }

    /// <summary>탐색기 왼쪽에 따로 뜨는 위치들: 와이파이로 연결된 휴대폰(CrossDevice), OneDrive 같은 클라우드 폴더.
    /// 탐색기가 쓰는 레지스트리 등록(Desktop\NameSpace)을 그대로 읽어서 같은 목록을 만든다.</summary>
    public record NavRoot(string Name, string Path, bool IsPhone);
    static List<NavRoot>? navRoots;
    public static List<NavRoot> NavRoots(bool refresh = false)
    {
        if (navRoots != null && !refresh) return MergeRoots(navRoots);
        var res = new List<NavRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var ns = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace");
            if (ns != null)
                foreach (var clsid in ns.GetSubKeyNames())
                {
                    try
                    {
                        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{clsid}");
                        if (k == null) continue;
                        if (k.GetValue("System.IsPinnedToNameSpaceTree") is int pin && pin == 0) continue;
                        using var bag = k.OpenSubKey(@"Instance\InitPropertyBag");
                        var target = bag?.GetValue("TargetFolderPath") as string;
                        if (string.IsNullOrEmpty(target)) continue;
                        target = Environment.ExpandEnvironmentVariables(target).TrimEnd('\\');
                        if (!Directory.Exists(target)) continue;
                        var name = k.GetValue("") as string;
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("@")) name = System.IO.Path.GetFileName(target);
                        if (seen.Add(target)) res.Add(new NavRoot(name, target, target.Contains("CrossDevice", StringComparison.OrdinalIgnoreCase)));
                    }
                    catch { }
                }
        }
        catch (Exception ex) { Log.Crash("NavRoots", ex); }
        try
        {
            var cd = System.IO.Path.Combine(User, "CrossDevice");
            if (Directory.Exists(cd))
                foreach (var d in Directory.GetDirectories(cd))
                    if (!seen.Contains(d) && !res.Any(r => d.StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase)) && seen.Add(d))
                        res.Add(new NavRoot(System.IO.Path.GetFileName(d), d, true));
        }
        catch { }
        Log.Trace("nav roots: " + string.Join(" | ", res.Select(r => $"{r.Name}={r.Path}")));
        navRoots = res;
        return MergeRoots(res);
    }
    /// <summary>윈도 등록 위치 + 사용자가 추가한 위치, 바꾼 이름 적용</summary>
    static List<NavRoot> MergeRoots(IEnumerable<NavRoot> roots) =>
        roots.Concat(Settings.CustomRoots).DistinctBy(r => r.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
            .Select(r => r with { Name = Settings.RootName(r.Path, r.Name) }).ToList();
    public static IEnumerable<NavRoot> VisibleNavRoots() => NavRoots().Where(r => (!r.IsPhone || Settings.ShowDevices) && !Settings.HiddenRoots.Contains(r.Path));
    static NavRoot? RootOf(string p) => VisibleNavRoots().Where(r => Same(r.Path, p) || p.StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Path.Length).FirstOrDefault();

    /// <summary>주소줄 단계: (표시 이름, 경로)</summary>
    public static List<(string Name, string Path)> Chain(string p)
    {
        var list = new List<(string, string)>();
        if (p == Home) { list.Add(("홈", Home)); return list; }
        if (p == PC) { list.Add((PcName, PC)); return list; }
        var nr = RootOf(p);
        if (nr != null)
        {
            // 휴대폰·OneDrive는 탐색기처럼 그 이름부터 시작
            list.Add((nr.Name, nr.Path));
            var acc = nr.Path;
            foreach (var seg in p.Substring(nr.Path.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries)) { acc += "\\" + seg; list.Add((seg, acc)); }
            return list;
        }
        if (IsUnc(p))
        {
            var parts = p.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) { list.Add((p, p)); return list; }
            var acc = $@"\\{parts[0]}\{parts[1]}";
            list.Add((Display(acc), acc));
            for (int k = 2; k < parts.Length; k++) { acc += "\\" + parts[k]; list.Add((parts[k], acc)); }
            return list;
        }
        list.Add((PcName, PC));
        var root = System.IO.Path.GetPathRoot(p) ?? p;
        list.Add((DriveLabel(root), root));
        var rest = p.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var cur = root.TrimEnd('\\');
        foreach (var seg in rest) { cur += "\\" + seg; list.Add((Display(cur), cur)); }
        return list;
    }

    static readonly EnumerationOptions OptsNoHidden = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        RecurseSubdirectories = false,
    };
    static readonly EnumerationOptions OptsAll = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
    };
    /// <summary>"숨김 항목 표시"를 켜면 숨김도 읽되, 숨김+시스템(보호된 OS 파일)은 윈도 탐색기처럼 계속 뺌</summary>
    static EnumerationOptions Opts => Settings.ShowHidden ? OptsAll : OptsNoHidden;
    static bool Protected(FileSystemInfo f) => Settings.ShowHidden && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System);

    static string TypeOf(FileSystemInfo f)
    {
        var e = f.Extension;
        if (e.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return "바로 가기";
        if (e.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return "응용 프로그램";
        if (e.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return "압축(ZIP) 폴더";
        return string.IsNullOrEmpty(e) ? "파일" : e.TrimStart('.').ToUpperInvariant() + " 파일";
    }

    /// <summary>폴더 내용 (백그라운드에서 호출)</summary>
    public static List<FileItem> List(string p)
    {
        var res = new List<FileItem>();
        if (p == Home)
        {
            var src = Pins.Items.Count > 0 ? Pins.Items : Known.Select(k => (k.Name, k.Path)).ToList();
            foreach (var (name, path) in src)
                if (IsUnc(path) || Directory.Exists(path))
                    res.Add(new FileItem { Name = name, Path = path, IsFolder = true, TypeName = "즐겨찾기 고정", Modified = IsUnc(path) ? default : SafeTime(path) });
            return res;
        }
        if (p == PC)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                var root = d.Name;
                long free = -1, total = -1;
                try { if (d.DriveType != DriveType.Network && d.IsReady) { free = d.AvailableFreeSpace; total = d.TotalSize; } } catch { }
                res.Add(new FileItem { Name = DriveLabel(root), Path = root, IsFolder = true, IsDrive = true, DriveFree = free, DriveTotal = total, TypeName = d.DriveType == DriveType.Network ? "네트워크 드라이브" : "로컬 디스크" });
            }
            NavRoots(refresh: true);
            foreach (var r in VisibleNavRoots().Where(r => r.IsPhone))
                res.Add(new FileItem { Name = r.Name, Path = r.Path, IsFolder = true, IsDevice = true, TypeName = "휴대폰 (와이파이 연결)" });
            res.AddRange(ShellNs.Devices());
            return res;
        }
        if (ShellNs.Is(p)) return ShellNs.List(p);
        var di = new DirectoryInfo(p);
        foreach (var f in di.EnumerateFileSystemInfos("*", Opts))
        {
            if (Protected(f)) continue;
            var it = MakeItem(f, null);
            if (it != null) res.Add(it);
        }
        return res;
    }

    static FileItem? MakeItem(FileSystemInfo f, string? location)
    {
        try
        {
            bool dir = (f.Attributes & FileAttributes.Directory) != 0;
            return new FileItem
            {
                Name = f.Name,
                Path = f.FullName,
                IsFolder = dir,
                Modified = f.LastWriteTime,
                Size = dir ? -1 : ((FileInfo)f).Length,
                TypeName = dir ? "파일 폴더" : TypeOf(f),
                Location = location ?? "",
            };
        }
        catch { return null; }
    }

    static readonly EnumerationOptions DeepOpts = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        RecurseSubdirectories = true,
        MatchCasing = MatchCasing.CaseInsensitive,
    };
    public const int SearchLimit = 3000;

    /// <summary>하위 폴더까지 이름 검색 (백그라운드). progress는 찾은 개수.</summary>
    /// <summary>"하위 폴더 파일까지 보기"는 최대 이만큼</summary>
    public const int FlatLimit = 20000;

    /// <summary>filesOnly: 폴더는 빼고 파일만 ("하위 폴더 파일까지 보기")</summary>
    public static List<FileItem> Search(string root, string query, CancellationToken ct, Action<int>? progress, bool filesOnly = false, int limit = SearchLimit)
    {
        var roots = root == Home ? Known.Select(k => k.Path).Where(Directory.Exists).ToList() : new List<string> { root };
        var res = new List<FileItem>();
        var pattern = query.Contains('*') || query.Contains('?') ? query : "*" + query + "*";
        foreach (var r in roots)
        {
            foreach (var f in new DirectoryInfo(r).EnumerateFileSystemInfos(pattern, DeepOpts))
            {
                ct.ThrowIfCancellationRequested();
                if (filesOnly && f is DirectoryInfo) continue;
                var it = MakeItem(f, System.IO.Path.GetDirectoryName(f.FullName));
                if (it != null) res.Add(it);
                if (res.Count % 100 == 0) progress?.Invoke(res.Count);
                if (res.Count >= limit) return res;
            }
        }
        return res;
    }

    public static string UniqueName(string folder, string name)
    {
        if (!Directory.Exists(System.IO.Path.Combine(folder, name)) && !File.Exists(System.IO.Path.Combine(folder, name))) return name;
        for (int k = 2; ; k++)
        {
            var n = $"{name} ({k})";
            if (!Directory.Exists(System.IO.Path.Combine(folder, n)) && !File.Exists(System.IO.Path.Combine(folder, n))) return n;
        }
    }

    /// <summary>트리용 하위 폴더 (백그라운드에서 호출)</summary>
    public static List<(string Name, string Path)> SubFolders(string p)
    {
        if (p == Home) return Known.Where(k => Directory.Exists(k.Path)).Select(k => (k.Name, k.Path)).ToList();
        if (p == PC) return DriveInfo.GetDrives().Select(d => (DriveLabel(d.Name), d.Name)).Concat(ShellNs.Devices().Select(d => (d.Name, d.Path))).ToList();
        if (ShellNs.Is(p)) return ShellNs.List(p).Where(x => x.IsFolder).Select(x => (x.Name, x.Path)).ToList();
        var list = new List<(string, string)>();
        foreach (var d in new DirectoryInfo(p).EnumerateDirectories("*", Opts)) if (!Protected(d)) list.Add((d.Name, d.FullName));
        list.Sort((a, b) => NaturalCompare(a.Item1, b.Item1));
        return list;
    }

    static DateTime SafeTime(string p) { try { return Directory.GetLastWriteTime(p); } catch { return default; } }
}

// ---------------- 저장 상태 ----------------
public sealed class TabSave { public string Path { get; set; } = Places.Home; public string Sort { get; set; } = "name"; public bool Desc { get; set; } public int View { get; set; } }
public sealed class PaneSave { public List<TabSave> Tabs { get; set; } = new(); public int Sel { get; set; } public bool Tree { get; set; } = true; public double? TreeWidth { get; set; } public int Target { get; set; } = -1; }
public sealed class AppState
{
    public int Layout { get; set; } = 4;
    public double ColR { get; set; } = 0.5;
    public double RowR { get; set; } = 0.5;
    public bool ShowDevices { get; set; } = true;
    public bool FoldersLast { get; set; }
    public bool ShowHidden { get; set; }
    public List<string> HiddenRoots { get; set; } = new();
    public List<Places.NavRoot> CustomRoots { get; set; } = new();
    public Dictionary<string, string> RootNames { get; set; } = new();
    public string Scheme { get; set; } = "light";
    public string? FrameColor { get; set; }
    public string? PaneBorderColor { get; set; }
    public string? ActiveBorderColor { get; set; }
    public string? FlatColor { get; set; }
    public int FlatOpacity { get; set; } = 30;
    public int TreeRowHeight { get; set; } = 28;
    public List<PaneSave>? Panes { get; set; }

    static string FilePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuadExplorer", "state.json");

    public static AppState Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) { Log.Crash("StateLoad", ex); }
        return new();
    }
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Crash("StateSave", ex); }
    }
}
