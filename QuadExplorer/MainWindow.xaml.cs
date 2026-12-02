using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace QuadExplorer;

public sealed partial class MainWindow : Window
{
    readonly PaneControl[] panes = new PaneControl[4];
    readonly Splitter vSplit, hSplit;
    readonly Dictionary<int, ToggleButton> layoutBtns = new();
    int layout;
    double colR, rowR;
    PaneControl? active;
    bool managingRoots;

    public MainWindow()
    {
        InitializeComponent();
        var st = AppState.Load();
        Theme.Init(st.Scheme);
        Root.RequestedTheme = Theme.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        Theme.FrameColor = st.FrameColor;
        Theme.PaneBorderColor = st.PaneBorderColor;
        Theme.ActiveBorderColor = st.ActiveBorderColor;
        Theme.FlatColor = st.FlatColor;
        Theme.FlatOpacity = st.FlatOpacity;
        Theme.UpdateFlat();
        Theme.TreeRowHeight = Math.Clamp(st.TreeRowHeight, Theme.TreeRowMin, Theme.TreeRowMax);
        Root.Background = Theme.CustomBrush(Theme.FrameColor, Theme.WindowBg);
        Title = "쿼드 탐색기";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        try
        {
            var tb = AppWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = Theme.IsDark ? Colors.White : Colors.Black;
            tb.ButtonHoverBackgroundColor = Theme.IsDark ? ColorHelper.FromArgb(40, 255, 255, 255) : ColorHelper.FromArgb(25, 0, 0, 0);
            tb.ButtonHoverForegroundColor = Theme.IsDark ? Colors.White : Colors.Black;
        }
        catch (Exception ex) { Log.Crash("TitleBar", ex); }

        layout = st.Layout is 1 or 2 or 4 ? st.Layout : 4;
        colR = Math.Clamp(st.ColR, 0.15, 0.85);
        rowR = Math.Clamp(st.RowR, 0.15, 0.85);
        Settings.ShowDevices = st.ShowDevices;
        Settings.FoldersLast = st.FoldersLast;
        Settings.ShowHidden = st.ShowHidden;
        Settings.HiddenRoots = new HashSet<string>(st.HiddenRoots ?? new(), StringComparer.OrdinalIgnoreCase);
        Settings.CustomRoots = st.CustomRoots ?? new();
        Settings.RootNames = new Dictionary<string, string>(st.RootNames ?? new(), StringComparer.OrdinalIgnoreCase);

        string[] defaults = { Places.Known[1].Path, Places.Known[2].Path, Places.Known[3].Path, Places.PC };
        for (int i = 0; i < 4; i++)
        {
            var save = st.Panes != null && i < st.Panes.Count ? st.Panes[i] : null;
            var p = new PaneControl(i, save, defaults[i]) { Host = this };
            p.Activated += SetActive;
            panes[i] = p;
            PanesHost.Children.Add(p);
        }

        vSplit = new Splitter(true);
        hSplit = new Splitter(false);
        vSplit.Dragged += pt => { if (PanesHost.ActualWidth > 0) { colR = Math.Clamp(pt.X / PanesHost.ActualWidth, 0.15, 0.85); ApplyGrid(); } };
        hSplit.Dragged += pt => { if (PanesHost.ActualHeight > 0) { rowR = Math.Clamp(pt.Y / PanesHost.ActualHeight, 0.15, 0.85); ApplyGrid(); } };
        vSplit.Reset += () => { colR = 0.5; ApplyGrid(); };
        hSplit.Reset += () => { rowR = 0.5; ApplyGrid(); };
        PanesHost.Children.Add(vSplit);
        PanesHost.Children.Add(hSplit);

        foreach (var n in new[] { 1, 2, 4 })
        {
            var b = new ToggleButton { Content = n == 1 ? "1칸" : n == 2 ? "2칸" : "4칸", FontSize = 12, Padding = new Thickness(10, 3, 10, 4), MinWidth = 0 };
            var k = n;
            b.Click += (s, e) => SetLayout(k);
            layoutBtns[n] = b;
            LayoutButtons.Children.Add(b);
        }

        var devToggle = new ToggleMenuFlyoutItem { Text = "휴대폰·카메라 같은 연결된 기기 보기", IsChecked = Settings.ShowDevices };
        devToggle.Click += (s, e) => { Settings.ShowDevices = devToggle.IsChecked; Save(); Settings.Raise(); };
        var settingsMenu = new MenuFlyout();
        settingsMenu.Items.Add(devToggle);
        settingsMenu.Items.Add(new MenuFlyoutSeparator());
        var schemeMenu = new MenuFlyoutSubItem { Text = "색 구성", Icon = new FontIcon { Glyph = "\uE790" } };
        foreach (var (key, label) in new[] { ("system", "윈도 설정 따라가기"), ("light", "하양 (윈도 11 밝은 테마)"), ("warm", "아이보리"), ("warmgray-l", "웜회색 (연하게)"), ("coolgray-l", "쿨회색 (연하게)"), ("gray", "회색"), ("warmgray-d", "웜회색 (진하게)"), ("coolgray-d", "쿨회색 (진하게)"), ("navy", "남색"), ("black", "검정") })
        {
            var it = new RadioMenuFlyoutItem { Text = label, GroupName = "scheme", IsChecked = Theme.Scheme == key };
            var k = key;
            it.Click += (s, e) => ChangeScheme(k);
            schemeMenu.Items.Add(it);
        }
        settingsMenu.Items.Add(schemeMenu);
        var borderItem = new MenuFlyoutItem { Text = "테두리 색 사용자 지정…", Icon = new FontIcon { Glyph = "\uE790" } };
        borderItem.Click += (s, e) => ChangeBorderColors();
        settingsMenu.Items.Add(borderItem);
        var flatItem = new MenuFlyoutItem { Text = "하위 폴더 표시 색…", Icon = new FontIcon { Glyph = "\uE790" } };
        flatItem.Click += (s, e) => ChangeFlatColor();
        settingsMenu.Items.Add(flatItem);
        var rowItem = new MenuFlyoutItem { Text = "폴더 트리 줄 간격…", Icon = new FontIcon { Glyph = "" } };
        rowItem.Click += (s, e) => ChangeTreeRowHeight();
        settingsMenu.Items.Add(rowItem);
        var manage = new MenuFlyoutItem { Text = "휴대폰·클라우드 위치 관리…", Icon = new FontIcon { Glyph = "\uE8EA" } };
        manage.Click += (s, e) => ManageRoots();
        settingsMenu.Items.Add(manage);
        var setBtn = new Button { Content = new FontIcon { Glyph = "\uE713", FontSize = 14 }, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(4, 0, 0, 0), Flyout = settingsMenu };
        ToolTipService.SetToolTip(setBtn, "설정");
        LayoutButtons.Children.Add(setBtn);

        ApplyLayout();
        // 대상 칸 기본값: B가 A의 대상이 되도록 B를 먼저 활성 기록에 넣음
        for (int i = 1; i <= 3; i++) recent.Add(panes[i]);
        SetActive(panes[0]);
        FileClip.CutChanged += () => { foreach (var x in panes) x.RefreshCut(); };
        Activated += (s, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) FileClip.CheckStale(); };
        _ = Pins.Refresh();

        try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico")); } catch (Exception ex) { Log.Crash("Icon", ex); }
        try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1800, 1100)); } catch { }
        Closed += (s, e) => Save();
    }

    /// <summary>휴대폰·클라우드 위치: 이름 바꾸기 · 표시 끄기 · 목록에서 제거 · 직접 추가 + 윈도 설정(추가·완전 해제) 열기</summary>
    public async void ManageRoots()
    {
        if (managingRoots) return;
        managingRoots = true;
        try
        {
            var roots = await Task.Run(() => Places.NavRoots(refresh: true)
                .Concat(ShellNs.Devices(includeHidden: true).Select(d => new Places.NavRoot(d.Name, d.Path, true)))
                // 트리에서 숨긴 즐겨찾기 위치도 여기서 다시 켤 수 있게
                .Concat(Pins.Items.Where(p => Settings.HiddenRoots.Contains(p.Path)).Select(p => new Places.NavRoot(p.Name, p.Path, ShellNs.Is(p.Path))))
                .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList());
            var custom = Settings.CustomRoots.ToList();
            var panel = new StackPanel { Spacing = 6, MinWidth = 420 };
            panel.Children.Add(new TextBlock { Text = "이름을 바꾸거나 표시를 끌 수 있어요. 목록에서 제거해도 휴대폰 연결과 실제 파일은 유지됩니다. 같은 이름이어도 USB·와이파이 경로가 다를 수 있어요.", TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 6) });
            var boxes = new List<(CheckBox Box, TextBox Name, string Path)>();
            if (roots.Count == 0) panel.Children.Add(new TextBlock { Text = "연결된 휴대폰이나 클라우드 폴더가 없어요." });
            var entries = new StackPanel { Spacing = 12 };
            panel.Children.Add(entries);

            void AddEntry(Places.NavRoot r)
            {
                var row = new StackPanel { Spacing = 4 };
                var cb = new CheckBox { Content = "목록에 표시", IsChecked = !Settings.HiddenRoots.Contains(r.Path) };
                var name = new TextBox { Text = r.Name, Header = ShellNs.Is(r.Path) ? "USB · 휴대용 장치" : r.IsPhone ? "와이파이 · 휴대폰 위치" : "클라우드 · 폴더 위치" };
                row.Children.Add(name);
                row.Children.Add(new TextBlock { Text = r.Path, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                actions.Children.Add(cb);
                var remove = new Button { Content = "목록에서 제거" };
                remove.Click += (s, e) =>
                {
                    cb.IsChecked = false;
                    custom.RemoveAll(x => Places.Same(x.Path, r.Path));
                    row.Opacity = 0.6;
                };
                actions.Children.Add(remove);
                row.Children.Add(actions);
                boxes.Add((cb, name, r.Path));
                entries.Children.Add(row);
            }
            foreach (var r in roots) AddEntry(r);

            var addName = new TextBox { Header = "휴대폰·위치 추가", PlaceholderText = "표시 이름" };
            var addPath = new TextBox { PlaceholderText = "연결된 휴대폰 폴더 또는 네트워크 경로" };
            var addPhone = new CheckBox { Content = "휴대폰 위치", IsChecked = true };
            var add = new Button { Content = "위치 추가" };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            add.Click += (s, e) =>
            {
                var path = Environment.ExpandEnvironmentVariables(addPath.Text.Trim());
                var name = addName.Text.Trim();
                if (name.Length == 0 || !System.IO.Path.IsPathFullyQualified(path)) { error.Text = "이름과 전체 폴더 경로를 입력하세요."; return; }
                try { path = System.IO.Path.GetFullPath(path).TrimEnd('\\') + (System.IO.Path.GetPathRoot(path) == path ? "\\" : ""); }
                catch { error.Text = "올바른 폴더 경로를 입력하세요."; return; }
                if (boxes.Any(x => Places.Same(x.Path.TrimEnd('\\'), path.TrimEnd('\\')))) { error.Text = "이미 등록된 경로입니다. 위 목록에서 표시를 켜세요."; return; }
                var root = new Places.NavRoot(name, path, addPhone.IsChecked == true);
                custom.Add(root);
                AddEntry(root);
                boxes[^1].Box.IsChecked = true;
                addName.Text = "";
                addPath.Text = "";
                error.Text = "추가했습니다. 저장을 누르면 적용됩니다.";
            };
            panel.Children.Add(addName);
            panel.Children.Add(addPath);
            panel.Children.Add(addPhone);
            panel.Children.Add(add);
            panel.Children.Add(error);

            var winBtn = new HyperlinkButton { Content = "새 휴대폰 연결 · 윈도에서 완전히 연결 해제 → 윈도 설정 열기", Margin = new Thickness(0, 8, 0, 0) };
            winBtn.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:mobile-devices") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Crash("OpenSettings", ex); }
            };
            panel.Children.Add(winBtn);
            var dlg = new ContentDialog
            {
                Title = "휴대폰·클라우드 위치 관리",
                Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
                PrimaryButtonText = "저장",
                CloseButtonText = "취소",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
                RequestedTheme = Root.ActualTheme,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            foreach (var (box, name, path) in boxes)
            {
                if (box.IsChecked == true) Settings.HiddenRoots.Remove(path);
                else Settings.HiddenRoots.Add(path);
                if (!string.IsNullOrWhiteSpace(name.Text)) Settings.RootNames[path] = name.Text.Trim();
            }
            Settings.CustomRoots = custom;
            Save();
            Settings.Raise();
        }
        catch (Exception ex) { Log.Crash("ManageRoots", ex); }
        finally { managingRoots = false; }
    }

    /// <summary>색 구성 바꾸기: 저장하고 앱을 다시 켜서 적용</summary>
    async void ChangeScheme(string key)
    {
        if (key == Theme.Scheme) return;
        Theme.Scheme = key;
        Save();
        var dlg = new ContentDialog
        {
            Title = "색 구성을 바꿨어요",
            Content = "앱을 다시 켜면 적용돼요. 지금 다시 켤까요? (열려 있는 칸과 탭은 그대로 돌아와요)",
            PrimaryButtonText = "지금 다시 켜기",
            CloseButtonText = "나중에",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Crash("Restart", ex); return; }
        Close();
    }

    /// <summary>테두리 색 사용자 지정: 외부 프레임(칸 사이 배경) · 내부 칸 테두리 · 선택한 칸 테두리. 바로 적용되고 저장됨</summary>
    async void ChangeBorderColors()
    {
        var sections = new StackPanel { Spacing = 12 };
        var pickers = new List<(CheckBox UseDefault, ColorPicker Picker)>();
        foreach (var (label, value, fallback) in new (string, string?, Brush)[]
        {
            ("외부 프레임 · 칸 사이 배경", Theme.FrameColor, Theme.WindowBg),
            ("내부 칸 테두리", Theme.PaneBorderColor, Theme.Res("CardStrokeColorDefaultBrush")),
            ("선택한 칸 테두리", Theme.ActiveBorderColor, Theme.Res("AccentFillColorDefaultBrush")),
        })
        {
            var useDefault = new CheckBox { Content = "기본 색 사용", IsChecked = value == null };
            var picker = new ColorPicker
            {
                Color = ((SolidColorBrush)Theme.CustomBrush(value, fallback)).Color,
                IsAlphaEnabled = false, IsAlphaSliderVisible = false, IsAlphaTextInputVisible = false,
                IsColorSliderVisible = true, IsHexInputVisible = true,
            };
            picker.ColorChanged += (s, e) => useDefault.IsChecked = false;
            ToolTipService.SetToolTip(useDefault, "체크하면 기본 색으로 복원해요. 색을 고르면 사용자 지정으로 바뀌어요.");
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(useDefault);
            body.Children.Add(picker);
            sections.Children.Add(new Expander { Header = label, Content = body, HorizontalAlignment = HorizontalAlignment.Stretch });
            pickers.Add((useDefault, picker));
        }
        var dialog = new ContentDialog
        {
            Title = "테두리 색 사용자 지정",
            Content = new ScrollViewer { Content = sections, MaxHeight = 520 },
            PrimaryButtonText = "적용",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        string? Value(int i)
        {
            var (cb, p) = pickers[i];
            return cb.IsChecked == true ? null : $"#{p.Color.R:X2}{p.Color.G:X2}{p.Color.B:X2}";
        }
        Theme.FrameColor = Value(0);
        Theme.PaneBorderColor = Value(1);
        Theme.ActiveBorderColor = Value(2);
        Root.Background = Theme.CustomBrush(Theme.FrameColor, Theme.WindowBg);
        foreach (var pane in panes) pane.SetActive(pane == active);
        Save();
        Log.Trace("BorderColors applied");
    }

    /// <summary>하위 폴더 항목 표시 색: 버튼과 목록의 위치 칸이 같은 색. 움직이는 대로 바로 보이고, 취소하면 되돌림</summary>
    async void ChangeFlatColor()
    {
        string? oldColor = Theme.FlatColor; int oldOpacity = Theme.FlatOpacity;
        var useDefault = new CheckBox { Content = "기본 색 (청록)", IsChecked = Theme.FlatColor == null };
        var picker = new ColorPicker
        {
            Color = Theme.FlatSolid.Color,
            IsAlphaEnabled = false, IsAlphaSliderVisible = false, IsAlphaTextInputVisible = false,
            IsColorSliderVisible = true, IsHexInputVisible = true,
        };
        var slider = new Slider { Minimum = 5, Maximum = 100, StepFrequency = 5, Value = Theme.FlatOpacity, Header = "칸 칠 진하기 (%)" };
        var sample = new Border { Height = 28, CornerRadius = new CornerRadius(4), Background = Theme.FlatBrush, BorderBrush = Theme.FlatSolid, BorderThickness = new Thickness(1), Child = new TextBlock { Text = @"D:\예시\하위 폴더", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center } };
        bool loading = true;
        void Preview()
        {
            Theme.FlatColor = useDefault.IsChecked == true ? null : $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            Theme.FlatOpacity = (int)slider.Value;
            Theme.UpdateFlat();
        }
        picker.ColorChanged += (s, e) => { if (loading) return; useDefault.IsChecked = false; Preview(); };
        useDefault.Click += (s, e) =>
        {
            if (useDefault.IsChecked == true) { loading = true; picker.Color = ((SolidColorBrush)Theme.CustomBrush(Theme.FlatDefault, Theme.FlatSolid)).Color; loading = false; }
            Preview();
        };
        slider.ValueChanged += (s, e) => { if (!loading) Preview(); };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = "하위 폴더 항목 표시를 켜면 버튼과 목록의 위치 칸이 이 색으로 칠해져요.", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        body.Children.Add(sample);
        body.Children.Add(slider);
        body.Children.Add(useDefault);
        body.Children.Add(picker);
        loading = false;
        var dialog = new ContentDialog
        {
            Title = "하위 폴더 표시 색",
            Content = new ScrollViewer { Content = body, MaxHeight = 560 },
            PrimaryButtonText = "적용",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            Theme.FlatColor = oldColor; Theme.FlatOpacity = oldOpacity; Theme.UpdateFlat();
            return;
        }
        Preview();
        Save();
        Log.Trace($"FlatColor applied {Theme.FlatColor ?? "default"} {Theme.FlatOpacity}%");
    }

    /// <summary>폴더 트리 줄 간격: 슬라이더를 움직이는 대로 모든 칸 트리에 바로 반영, 취소하면 되돌림</summary>
    async void ChangeTreeRowHeight()
    {
        int old = Theme.TreeRowHeight;
        void Apply(int h) { Theme.TreeRowHeight = h; foreach (var p in panes) p?.ApplyTreeRowHeight(); }
        var slider = new Slider { Minimum = Theme.TreeRowMin, Maximum = Theme.TreeRowMax, StepFrequency = 1, Value = old, Header = "줄 높이 (px, 윈도 기본 28)" };
        slider.ValueChanged += (s, e) => Apply((int)e.NewValue);
        var reset = new HyperlinkButton { Content = "기본값 28로" };
        reset.Click += (s, e) => slider.Value = 28;
        var body = new StackPanel { Spacing = 8, MinWidth = 300 };
        body.Children.Add(new TextBlock { Text = "움직이는 대로 왼쪽 폴더 트리에 바로 보여요.", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(slider);
        body.Children.Add(reset);
        var dialog = new ContentDialog
        {
            Title = "폴더 트리 줄 간격",
            Content = body,
            PrimaryButtonText = "적용",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Root.ActualTheme,
        };
        dialog.Resources["ContentDialogSmokeFill"] = new SolidColorBrush(Colors.Transparent);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) { Apply(old); return; }
        Apply((int)slider.Value);
        Save();
        Log.Trace($"TreeRowHeight applied {Theme.TreeRowHeight}");
    }

    public void Save()
    {
        var st = new AppState { Layout = layout, ColR = colR, RowR = rowR, ShowDevices = Settings.ShowDevices, FoldersLast = Settings.FoldersLast, ShowHidden = Settings.ShowHidden, Scheme = Theme.Scheme, FrameColor = Theme.FrameColor, PaneBorderColor = Theme.PaneBorderColor, ActiveBorderColor = Theme.ActiveBorderColor, FlatColor = Theme.FlatColor, FlatOpacity = Theme.FlatOpacity, TreeRowHeight = Theme.TreeRowHeight, HiddenRoots = Settings.HiddenRoots.ToList(), CustomRoots = Settings.CustomRoots, RootNames = Settings.RootNames, Panes = panes.Select(p => p.GetSave()).ToList() };
        st.Save();
    }

    void SetActive(PaneControl p)
    {
        if (active == p) return;
        active = p;
        recent.Remove(p);
        recent.Insert(0, p);
        foreach (var x in panes) x.SetActive(x == p);
        UpdateTargets();
    }

    // ================= 대상 칸 (복사·이동) =================
    /// <summary>활성화된 순서 (맨 앞이 지금 칸)</summary>
    readonly List<PaneControl> recent = new();
    bool Shown(PaneControl p) => p.Index < layout;

    /// <summary>p에서 F5/F6 할 때 대상 칸: 고정한 칸이 보이면 그 칸, 아니면 최근에 쓴 다른 칸</summary>
    public PaneControl? TargetFor(PaneControl p)
    {
        if (p.TargetIndex is >= 0 and < 4 && p.TargetIndex != p.Index && Shown(panes[p.TargetIndex])) return panes[p.TargetIndex];
        return recent.FirstOrDefault(x => x != p && Shown(x)) ?? panes.FirstOrDefault(x => x != p && Shown(x));
    }
    public int VisibleCount => layout;
    /// <summary>그림 미리보기를 띄울 옆 칸 (A↔B, C↔D). 1칸이면 없음</summary>
    public PaneControl? PreviewPaneFor(PaneControl p) => layout > 1 && Shown(panes[p.Index ^ 1]) ? panes[p.Index ^ 1] : null;
    public void UpdateTargets() { foreach (var x in panes) x.UpdateTargetUI(); }

    /// <summary>복사·이동 뒤 해당 폴더를 보고 있는 칸들을 새로 읽음 (selectIn 폴더에서는 names를 선택)</summary>
    public void RefreshFolders(ICollection<string> folders, string? selectIn = null, IEnumerable<string>? names = null)
    {
        foreach (var x in panes) x.ReloadIfShowing(folders, selectIn, names);
    }

    void SetLayout(int n)
    {
        layout = n;
        ApplyLayout();
        if (active != null && active.Visibility != Visibility.Visible) SetActive(panes[0]);
        UpdateTargets();
        Save();
    }

    void ApplyGrid()
    {
        var g = PanesHost;
        g.ColumnDefinitions.Clear();
        g.RowDefinitions.Clear();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(colR, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - colR, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowR, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - rowR, GridUnitType.Star) });
    }

    static void Put(FrameworkElement e, int row, int col, int rowSpan, int colSpan)
    {
        Grid.SetRow(e, row); Grid.SetColumn(e, col);
        Grid.SetRowSpan(e, rowSpan); Grid.SetColumnSpan(e, colSpan);
        e.Visibility = Visibility.Visible;
    }

    void ApplyLayout()
    {
        ApplyGrid();
        foreach (var p in panes) p.Visibility = Visibility.Collapsed;
        vSplit.Visibility = Visibility.Collapsed;
        hSplit.Visibility = Visibility.Collapsed;
        if (layout == 1)
        {
            Put(panes[0], 0, 0, 3, 3);
        }
        else if (layout == 2)
        {
            Put(panes[0], 0, 0, 3, 1);
            Put(panes[1], 0, 2, 3, 1);
            Put(vSplit, 0, 1, 3, 1);
        }
        else
        {
            Put(panes[0], 0, 0, 1, 1);
            Put(panes[1], 0, 2, 1, 1);
            Put(panes[2], 2, 0, 1, 1);
            Put(panes[3], 2, 2, 1, 1);
            Put(vSplit, 0, 1, 3, 1);
            Put(hSplit, 1, 0, 1, 3);
        }
        foreach (var (n, b) in layoutBtns) b.IsChecked = n == layout;
    }
}

/// <summary>칸 사이 크기 조절 막대 (드래그 · 더블클릭으로 균등)</summary>
public sealed class Splitter : Grid
{
    public event Action<Windows.Foundation.Point>? Dragged;
    public event Action? Reset;
    /// <summary>드래그를 끝냈을 때 (놓는 순간)</summary>
    public event Action? DragCompleted;
    bool down;

    public Splitter(bool vertical)
    {
        Background = new SolidColorBrush(Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(vertical ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
        PointerPressed += (s, e) => { down = CapturePointer(e.Pointer); e.Handled = true; };
        PointerMoved += (s, e) =>
        {
            if (down && Parent is UIElement host) Dragged?.Invoke(e.GetCurrentPoint(host).Position);
        };
        PointerReleased += (s, e) => { bool was = down; down = false; ReleasePointerCapture(e.Pointer); if (was) DragCompleted?.Invoke(); };
        PointerCaptureLost += (s, e) => down = false;
        DoubleTapped += (s, e) => Reset?.Invoke();
    }
}
