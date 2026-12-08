using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.System;

namespace QuadExplorer;

public sealed class TabState
{
    public string Path = Places.Home;
    public List<string> Hist = new();
    public int Hi = -1;
    public string SortKey = "name";
    public bool Desc;
    public int View;
    public string Search = "";
}

/// <summary>한 칸: 탭 줄(+툴바) / 주소줄·검색 / 폴더 트리 + 목록 / 상태 표시줄</summary>
public sealed class PaneControl : UserControl
{
    public int Index { get; }
    public event Action<PaneControl>? Activated;
    public event Action? StateChanged;

    static readonly string[] ViewNames = { "자세히", "목록", "내용", "타일", "작은 아이콘", "보통 아이콘", "큰 아이콘", "아주 큰 아이콘", "초대형 아이콘", "특대 아이콘", "최대 아이콘" };
    /// <summary>툴바 슬라이더 옆 짧은 표시 (메뉴·툴팁은 ViewNames 그대로)</summary>
    static readonly string[] ViewShort = { "자세히", "목록", "내용", "타일", "소", "중", "대", "특대", "초대", "거대", "최대" };
    static readonly int[] ThumbPx = { 16, 16, 40, 56, 16, 64, 100, 200, 400, 600, 800 };
    static readonly (string Key, string Label)[] Sorts = { ("name", "Name"), ("date", "Date"), ("type", "Type"), ("size", "Size") };

    readonly Border frame, letterBox, treeBorder;
    readonly TextBlock letter, status, viewLabel;
    readonly TabView tabs;
    readonly Button backBtn, fwdBtn, upBtn, treeBtn, newFolderBtn, pinBtn, copyToBtn, moveToBtn;
    readonly DropDownButton targetBtn;
    readonly TextBlock targetLabel;
    readonly FontIcon targetPin;
    /// <summary>고정한 대상 칸 (-1 = 자동: 최근에 쓴 칸)</summary>
    public int TargetIndex { get; private set; } = -1;
    public MainWindow? Host { get; set; }
    readonly Grid addrHost, head;
    readonly ScrollViewer crumbs;
    readonly StackPanel crumbPanel;
    readonly TextBox addrBox;
    readonly AutoSuggestBox searchBox;
    readonly Slider viewSlider;
    readonly TreeView tree;
    readonly ColumnDefinition treeCol;
    readonly Splitter treeSplitter;
    readonly Grid fileContent;
    readonly ToggleButton foldersOnlyBtn, structBtn;
    const double DefaultTreeWidth = 220;
    /// <summary>폴더 트리 너비 (드래그로 조절, 칸마다 저장)</summary>
    double treeWidth;
    readonly ListView list;
    readonly GridView grid;
    readonly Border dropZone;
    readonly TextBlock dropAction, dropPath;
    readonly Dictionary<string, ToggleButton> sortBtns = new();
    readonly Dictionary<string, Button> headBtns = new();
    /// <summary>보기 11종 + 용량 화면 전용(DriveView)</summary>
    readonly DataTemplate[] templates = new DataTemplate[12];
    const int DriveView = 11, DriveIconPx = 48;
    List<(string Name, string Path)> crumbItems = new();
    List<FileItem> loaded = new(), shown = new();
    int loadGen;
    bool treeOn = true, settingSlider;
    string? lastError;
    /// <summary>다음 Load 뒤에 선택할 이름들 (새 폴더, 붙여 넣은 항목)</summary>
    HashSet<string>? selectAfterLoad;
    CancellationTokenSource? searchCts;
    DispatcherTimer? searchDebounce;
    readonly Grid listArea;
    readonly StackPanel toolbar, sortGroup, viewGroup;
    readonly DropDownButton sortDrop, viewDrop;
    /// <summary>툴바 줄이기 단계 0~5 (ApplyCompact)</summary>
    int compactLevel;
    readonly Border previewLayer;
    readonly Image previewImg;
    readonly TextBlock previewName, previewInfo, previewTextBox;
    int previewGen;

    TabState? Cur => (tabs.SelectedItem as TabViewItem)?.Tag as TabState;
    ListViewBase ActiveView => Cur is not { } t || !IsDriveScreen(t) && t.View is 0 or 2 ? list : grid;
    /// <summary>용량(내 PC) 화면은 보기와 상관없이 드라이브별 사용량 막대 타일</summary>
    static bool IsDriveScreen(TabState t) => t.Path == Places.PC && t.Search.Length == 0;
    int CurThumbPx => Cur is { } t && IsDriveScreen(t) ? DriveIconPx : ThumbPx[Cur?.View ?? 0];

    public PaneControl(int index, PaneSave? save, string defaultPath)
    {
        Index = index;
        for (int v = 0; v < templates.Length; v++) templates[v] = (DataTemplate)XamlReader.Load(TemplateXaml(v));

        // ---------- 탭 줄 + 칸 툴바 ----------
        letter = new TextBlock { Text = ((char)('A' + index)).ToString(), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        letterBox = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(5), Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1), Child = letter };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        newFolderBtn = IconBtn("", "새 폴더 (Ctrl+Shift+N)");
        newFolderBtn.Click += (s, e) => NewFolder();
        // 순서: 즐겨찾기 고정 | 폴더만 표시 · 폴더 구조 열기 · 하위 폴더 항목 표시 · 새 폴더 (사용자 결정 2026-12-01)
        pinBtn = IconBtn("\uE718", "선택한 폴더를 즐겨찾기에 고정 / 해제 (선택이 없으면 지금 폴더)");
        pinBtn.Click += (s, e) => TogglePinSelected();
        toolbar.Children.Add(pinBtn);
        foldersOnlyBtn = new ToggleButton { Content = new FontIcon { Glyph = "\uE8B7", FontSize = 14 }, Padding = new Thickness(9, 8, 9, 8), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(foldersOnlyBtn, "폴더만 표시");
        ToolTipService.SetToolTip(foldersOnlyBtn, "폴더만 표시 / 파일 다시 표시");
        foldersOnlyBtn.Click += (s, e) => ApplyView();
        toolbar.Children.Add(foldersOnlyBtn);
        // 폴더 구조 열기: 폴더 트리에서 지금 폴더의 하위 폴더를 전부 펼침, 다시 누르면 접음 (목록은 그대로)
        structBtn = new ToggleButton { Content = new FontIcon { Glyph = "\uE838", FontSize = 14 }, Padding = new Thickness(9, 8, 9, 8), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(structBtn, "폴더 구조 열기");
        ToolTipService.SetToolTip(structBtn, "폴더 구조 열기 (폴더 트리에서 하위 폴더 전부 펼침) · 다시 누르면 접기");
        structBtn.Click += (s, e) => ToggleStruct();
        toolbar.Children.Add(structBtn);
        // 하위 폴더 안의 파일까지 한 목록으로 (토탈 커맨더의 브랜치 보기)
        // 검색창 옆 글자 버튼 (탐색기 검색의 "모든 하위 폴더" 자리)
        flatBtn = new ToggleButton { Content = ChainedFoldersIcon(), Padding = new Thickness(8, 7, 8, 7), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(flatBtn, "하위 폴더 항목 표시");
        ToolTipService.SetToolTip(flatBtn, "하위 폴더 항목 표시 (Ctrl+B) · 다시 누르면 원래대로");
        flatBtn.Click += (s, e) => ToggleFlat();
        // 켜졌을 때 색 = 목록 위치 칸 색 (설정 > 하위 폴더 표시 색)
        foreach (var vs in new[] { "", "PointerOver", "Pressed" })
        {
            flatBtn.Resources["ToggleButtonBackgroundChecked" + vs] = Theme.FlatBrush;
            flatBtn.Resources["ToggleButtonBorderBrushChecked" + vs] = Theme.FlatSolid;
            flatBtn.Resources["ToggleButtonForegroundChecked" + vs] = new SolidColorBrush(Theme.IsDark ? Microsoft.UI.Colors.White : Microsoft.UI.ColorHelper.FromArgb(0xE4, 0, 0, 0));
        }
        toolbar.Children.Add(flatBtn);
        toolbar.Children.Add(newFolderBtn);
        toolbar.Children.Add(Sep());
        // 대상 칸으로 복사·이동 (F5/F6) + 대상 칸 고르기
        TargetIndex = save?.Target ?? -1;
        copyToBtn = IconBtn("", "");
        copyToBtn.Click += (s, e) => _ = TransferToTarget(false);
        moveToBtn = IconBtn("", "");
        moveToBtn.Click += (s, e) => _ = TransferToTarget(true);
        targetLabel = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        targetPin = new FontIcon { Glyph = "", FontSize = 11, Margin = new Thickness(4, 0, 0, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var targetContent = new StackPanel { Orientation = Orientation.Horizontal };
        targetContent.Children.Add(targetLabel);
        targetContent.Children.Add(targetPin);
        targetBtn = new DropDownButton { Content = targetContent, FontSize = 12, Padding = new Thickness(8, 3, 6, 4), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Background = Theme.Transparent, BorderThickness = new Thickness(0) };
        targetBtn.Flyout = new MenuFlyout();
        ((MenuFlyout)targetBtn.Flyout).Opening += (s, e) => BuildTargetMenu((MenuFlyout)s!);
        // 대상 칸 복사·이동 버튼은 화면에서 뺌 (사용자 결정 2026-12-01). 하위 폴더 항목 표시는 폴더 버튼 줄로 옮김
        // 정렬·보기: 넓으면 버튼·슬라이더, 칸이 좁으면 탐색기처럼 [정렬 ▾] [보기 ▾] 풀다운으로 (ApplyCompact)
        sortGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, label) in Sorts)
        {
            var b = new ToggleButton { Content = label, FontSize = 12, Padding = new Thickness(9, 3, 9, 4), MinWidth = 0 };
            var k = key;
            b.Click += (s, e) => SetSort(k);
            sortBtns[key] = b;
            sortGroup.Children.Add(b);
        }
        toolbar.Children.Add(sortGroup);
        sortDrop = CompactDrop("\uE8CB", "", BuildSortMenu);
        ToolTipService.SetToolTip(sortDrop, "정렬");
        toolbar.Children.Add(sortDrop);
        toolbar.Children.Add(Sep());
        viewGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        // 보기 크기: [−] 슬라이더 [+] (글자 표시 없음)
        Button ViewStep(string sign, int d, string tip)
        {
            var b = new Button { Content = sign, FontSize = 14, Padding = new Thickness(7, 0, 7, 2), MinWidth = 0, Background = Theme.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(b, tip);
            b.Click += (s, e) => { if (Cur is { } t) SetView(t.View + d); };
            return b;
        }
        viewGroup.Children.Add(ViewStep("−", -1, "작게"));
        viewSlider = new Slider { Minimum = 0, Maximum = 10, StepFrequency = 1, SmallChange = 1, LargeChange = 1, TickFrequency = 1, SnapsTo = SliderSnapsTo.Ticks, Width = 130, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, IsThumbToolTipEnabled = false };
        viewSlider.ValueChanged += (s, e) => { if (!settingSlider) SetView((int)Math.Round(e.NewValue)); };
        ToolTipService.SetToolTip(viewSlider, "보기 크기 · Ctrl+휠로도 바꿀 수 있어요");
        viewGroup.Children.Add(viewSlider);
        viewGroup.Children.Add(ViewStep("+", 1, "크게"));
        viewLabel = new TextBlock { FontSize = 12, Width = 40, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        toolbar.Children.Add(viewGroup);
        viewDrop = CompactDrop("\uECA5", "View", BuildViewMenu);
        toolbar.Children.Add(viewDrop);
        this.toolbar = toolbar;
        SizeChanged += (s, e) => ApplyCompact();

        tabs = new TabView
        {
            IsAddTabButtonVisible = false,   // 탭 추가 [+] 버튼 뺌 (사용자 결정 2026-12-01). 트리 우클릭 "새 탭에서 열기"는 그대로
            TabWidthMode = TabViewWidthMode.SizeToContent,
            CloseButtonOverlayMode = TabViewCloseButtonOverlayMode.OnPointerOver,
            TabStripHeader = letterBox,
            TabStripFooter = toolbar,
            VerticalAlignment = VerticalAlignment.Top,
        };
        tabs.AddTabButtonClick += (s, e) => AddTab(Cur?.Path ?? Places.Home, true, view: Cur?.View ?? 0);
        tabs.TabCloseRequested += (s, e) =>
        {
            if (tabs.TabItems.Count <= 1) return;
            int i = tabs.TabItems.IndexOf(e.Tab);
            tabs.TabItems.Remove(e.Tab);
            if (tabs.SelectedItem == null && tabs.TabItems.Count > 0) tabs.SelectedIndex = Math.Max(0, i - 1);
            UpdateClosable();
            StateChanged?.Invoke();
        };
        tabs.SelectionChanged += (s, e) => { if (Cur != null) { searchBox!.Text = Cur.Search == FlatQuery ? "" : Cur.Search; Load(); } };

        // ---------- 주소줄 / 검색 ----------
        treeBtn = IconBtn("", "폴더 트리 켜기/끄기");
        backBtn = IconBtn("", "뒤로 (Alt+←)");
        fwdBtn = IconBtn("", "앞으로 (Alt+→)");
        upBtn = IconBtn("", "상위 폴더 (Alt+↑)");
        treeBtn.Click += (s, e) => ToggleTree();
        backBtn.Click += (s, e) => HistGo(-1);
        fwdBtn.Click += (s, e) => HistGo(1);
        upBtn.Click += (s, e) => GoUp();

        // 주소줄: 이름 버튼 + ">" 버튼 (누르면 하위 폴더 목록과 "하위 폴더 항목 표시")
        crumbPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        crumbs = new ScrollViewer
        {
            Content = crumbPanel, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        addrBox = new TextBox { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Background = Theme.Transparent };
        addrBox.KeyDown += (s, e) =>
        {
            if (e.Key == VirtualKey.Enter) { var v = addrBox.Text; EndEdit(); Navigate(Places.Normalize(v)); ActiveView.Focus(FocusState.Programmatic); e.Handled = true; }
            else if (e.Key == VirtualKey.Escape) { EndEdit(); e.Handled = true; }
        };
        addrBox.LostFocus += (s, e) => EndEdit();

        addrHost = new Grid
        {
            Margin = new Thickness(4, 0, 0, 0),
            MinHeight = 32,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Theme.Res("ControlFillColorDefaultBrush"),
            BorderBrush = Theme.Res("ControlStrokeColorDefaultBrush"),
        };
        addrHost.Children.Add(crumbs);
        addrHost.Children.Add(addrBox);
        addrHost.Tapped += (s, e) =>
        {
            if (addrBox.Visibility == Visibility.Visible) return;
            if (IsInside<Button>(e.OriginalSource as DependencyObject)) return;
            BeginEdit();
        };

        searchBox = new AutoSuggestBox { Width = 200, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, QueryIcon = new SymbolIcon(Symbol.Find) };
        ToolTipService.SetToolTip(searchBox, "이 폴더와 하위 폴더에서 이름으로 검색 (Ctrl+F) · Esc로 해제");
        searchBox.QuerySubmitted += (s, a) => StartSearch(searchBox.Text);
        searchBox.TextChanged += (s, a) =>
        {
            if (a.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            searchDebounce ??= MakeDebounce();
            searchDebounce.Stop(); searchDebounce.Start();
        };
        searchBox.KeyDown += (s, e) => { if (e.Key == VirtualKey.Escape) { searchBox.Text = ""; StartSearch(""); ActiveView.Focus(FocusState.Programmatic); e.Handled = true; } };

        var nav = new Grid { Padding = new Thickness(6, 6, 6, 6), ColumnSpacing = 2 };
        // 순서: 트리 · 뒤로 · 앞으로 · 상위 · 새로 고침 · 주소 입력 | 주소줄 | 하위 폴더 · 검색
        for (int c = 0; c < 5; c++) nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 200 });
        var refreshBtn = IconBtn("", "현재 칸 새로 고침");
        refreshBtn.Click += (s, e) => Load();
        var editAddressBtn = IconBtn("", "주소 입력 (Ctrl+L)");
        editAddressBtn.Click += (s, e) => BeginEdit();
        searchBox.Width = double.NaN;
        Place(nav, treeBtn, 0); Place(nav, backBtn, 1); Place(nav, fwdBtn, 2); Place(nav, upBtn, 3); Place(nav, refreshBtn, 4);
        Place(nav, editAddressBtn, 5); Place(nav, addrHost, 6); Place(nav, searchBox, 8);

        // ---------- 트리 ----------
        tree = new TreeView { SelectionMode = TreeViewSelectionMode.Single, Padding = new Thickness(0, 4, 0, 8), ItemTemplate = (DataTemplate)XamlReader.Load(TreeTemplateXaml) };
        // 줄 높이는 템플릿(NavItem.RowHeight)이 정하도록 기본 최소 높이·위아래 여백을 없앰
        tree.Resources["TreeViewItemMinHeight"] = 0.0;
        tree.Resources["TreeViewItemPresenterPadding"] = new Thickness(0);
        tree.Expanding += OnTreeExpanding;
        tree.ItemInvoked += (s, a) =>
        {
            if (a.InvokedItem is TreeViewNode { Content: NavItem ni }) OpenNav(ni, false);
        };
        tree.RightTapped += OnTreeRightTapped;
        tree.CanDragItems = false;
        tree.CanReorderItems = false;
        tree.AllowDrop = true;
        tree.AddHandler(DragOverEvent, new DragEventHandler(OnDragOver), true);
        tree.AddHandler(DropEvent, new DragEventHandler(OnDrop), true);
        BuildTree();
        Settings.Changed += OnSettingsChanged;
        Settings.ViewChanged += () => { if (Cur != null && Cur.Path != Places.Home && Cur.Path != Places.PC) Load(); };
        Pins.Changed += () => { RefreshPinNodes(); if (Cur?.Path == Places.Home && Cur.Search.Length == 0) Load(); UpdatePinBtn(); };
        treeBorder = new Border { Child = tree, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Theme.Res("CardStrokeColorDefaultBrush") };

        // ---------- 목록 (자세히/내용 = ListView, 나머지 = GridView) ----------
        head = new Grid { Padding = new Thickness(18, 0, 30, 0), Height = 30, ColumnSpacing = 10, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Theme.Res("CardStrokeColorDefaultBrush") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        for (int c = 0; c < 4; c++)
        {
            var key = Sorts[c].Key;
            var hb = new Button
            {
                FontSize = 12,
                Background = Theme.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = c == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Opacity = 0.8,
            };
            hb.Click += (s, e) => SetSort(key);
            headBtns[key] = hb;
            Place(head, hb, c);
        }

        var listItemStyle = new Style(typeof(ListViewItem));
        listItemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 30.0));
        listItemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 0, 12, 0)));
        listItemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        list = new ListView { SelectionMode = ListViewSelectionMode.Extended, ItemContainerStyle = listItemStyle, IsTabStop = true };

        var gridItemStyle = new Style(typeof(GridViewItem));
        gridItemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(2)));
        gridItemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        gridItemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        gridItemStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        grid = new GridView { SelectionMode = ListViewSelectionMode.Extended, ItemContainerStyle = gridItemStyle, IsTabStop = true, Padding = new Thickness(6, 4, 6, 4), Visibility = Visibility.Collapsed };

        foreach (var v in new ListViewBase[] { list, grid })
        {
            v.DoubleTapped += (s, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is FileItem fi) Open(fi); };
            v.KeyDown += (s, e) =>
            {
                if (e.Key == VirtualKey.Enter && !IsDown(VirtualKey.Menu)) { if (((ListViewBase)s).SelectedItem is FileItem fi) Open(fi); e.Handled = true; }
                else if (e.Key == VirtualKey.Back) { GoUp(); e.Handled = true; }
            };
            v.SelectionChanged += (s, e) => { if (!bulkSelecting) { UpdateStatus(); UpdatePinBtn(); UpdateTargetUI(); UpdatePreview(); } };
            // 끌어서 옮기기: 다른 칸·탐색기·다른 앱과 주고받음
            v.CanDragItems = true;
            v.AllowDrop = true;
            v.DragItemsStarting += OnDragItemsStarting;
            v.DragItemsCompleted += OnDragItemsCompleted;
            v.RightTapped += (s, e) =>
            {
                var lv = (ListViewBase)s;
                var fi = (e.OriginalSource as FrameworkElement)?.DataContext as FileItem;
                if (fi != null && !lv.SelectedItems.Contains(fi)) { lv.SelectedItems.Clear(); lv.SelectedItem = fi; }
                if (fi == null) lv.SelectedItems.Clear();
                e.Handled = true;
                // 윈도 11 탐색기처럼: 기본 메뉴, Shift+우클릭은 바로 전체(예전) 메뉴
                if (IsDown(VirtualKey.Shift)) ShowShellMenu(fi != null);
                else ShowAppMenu(fi != null, (FrameworkElement)(e.OriginalSource as FrameworkElement ?? lv), e.GetPosition(e.OriginalSource as UIElement ?? lv));
            };
            // 빈 곳에서 끌면 사각형으로 여러 개 선택 (윈도 탐색기처럼)
            v.AddHandler(PointerPressedEvent, new PointerEventHandler(OnMarqueePressed), true);
            v.AddHandler(PointerMovedEvent, new PointerEventHandler(OnMarqueeMoved), true);
            v.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnMarqueeReleased), true);
            v.PointerCaptureLost += (s, e) => EndMarquee();
            v.ContainerContentChanging += (s, a) =>
            {
                if (a.Item is not FileItem fi) return;
                fi.Realized = !a.InRecycleQueue;
                if (a.InRecycleQueue) return;
                int px = CurThumbPx;
                // 레이아웃 도중에 이미지를 바꾸지 않도록 한 박자 뒤에 낮은 우선순위로
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = LoadThumb(fi, px));
            };
        }

        var listArea = new Grid();
        listArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listArea.Children.Add(head);
        Grid.SetRow(list, 1); listArea.Children.Add(list);
        Grid.SetRow(grid, 1); listArea.Children.Add(grid);
        marqueeRect = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(MarqueeColor(0xFF)), StrokeThickness = 1,
            Fill = new SolidColorBrush(MarqueeColor(0x40)), Visibility = Visibility.Collapsed,
        };
        marqueeLayer = new Canvas { IsHitTestVisible = false };
        marqueeLayer.Children.Add(marqueeRect);
        Grid.SetRow(marqueeLayer, 1); listArea.Children.Add(marqueeLayer);
        // 별도의 행을 확보하므로 파일이 가득 차도 확실한 드롭 공간이 남는다.
        dropAction = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        dropPath = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        var dropText = new StackPanel { Spacing = 5 };
        dropText.Children.Add(dropAction);
        dropText.Children.Add(dropPath);
        dropZone = new Border
        {
            Child = dropText, Padding = new Thickness(16), Margin = new Thickness(10),
            MinHeight = 88, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
            BorderBrush = Theme.Res("AccentFillColorDefaultBrush"),
            Background = Theme.Res("AccentFillColorTertiaryBrush"), Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dropZone, "현재 폴더에 놓기");
        Grid.SetRow(dropZone, 2); listArea.Children.Add(dropZone);
        // 옆 칸에서 그림·텍스트 파일을 고르면 이 칸의 목록 자리에 잠깐 미리보기
        previewImg = new Image { Stretch = Stretch.Uniform };
        previewTextBox = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, 맑은 고딕"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, IsTextScaleFactorEnabled = false, Visibility = Visibility.Collapsed,
        };
        previewName = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        previewInfo = new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        var previewText = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 0) };
        previewText.Children.Add(previewName);
        previewText.Children.Add(previewInfo);
        var previewGrid = new Grid();
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewGrid.Children.Add(previewImg);
        previewGrid.Children.Add(previewTextBox);
        Grid.SetRow(previewText, 1); previewGrid.Children.Add(previewText);
        previewLayer = new Border
        {
            Child = previewGrid, Padding = new Thickness(16), Background = Theme.PaneBg,
            IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };
        Grid.SetRowSpan(previewLayer, 3); listArea.Children.Add(previewLayer);
        this.listArea = listArea;
        listArea.AllowDrop = true;
        listArea.AddHandler(DragOverEvent, new DragEventHandler(OnDragOver), true);
        listArea.AddHandler(DropEvent, new DragEventHandler(OnDrop), true);
        listArea.DragLeave += (s, e) =>
        {
            var p = e.GetPosition(listArea);
            if (p.X <= 0 || p.Y <= 0 || p.X >= listArea.ActualWidth || p.Y >= listArea.ActualHeight)
            { HideDropZone(); SetDropHighlight(null); }
        };
        tree.DragLeave += (s, e) =>
        {
            var p = e.GetPosition(tree);
            if (p.X <= 0 || p.Y <= 0 || p.X >= tree.ActualWidth || p.Y >= tree.ActualHeight) SetDropHighlight(null);
        };
        Unloaded += (s, e) => HideDropZone();
        listArea.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);

        treeWidth = save?.TreeWidth is double tw && tw > 0 && !double.IsInfinity(tw) ? tw : DefaultTreeWidth;
        var content = fileContent = new Grid();
        treeSplitter = new Splitter(true) { Width = 6 };
        ToolTipService.SetToolTip(treeSplitter, "드래그하여 폴더 트리 너비 조절 · 두 번 클릭하여 기본 너비로 복원");
        treeSplitter.Dragged += p => { treeWidth = ClampTreeWidth(p.X - 3); UpdateTreeWidth(); };
        treeSplitter.DragCompleted += () => Host?.Save();
        treeSplitter.Reset += () => { treeWidth = DefaultTreeWidth; UpdateTreeWidth(); Host?.Save(); };
        content.SizeChanged += (s, e) => UpdateTreeWidth();
        treeCol = new ColumnDefinition { Width = new GridLength(DefaultTreeWidth) };
        content.ColumnDefinitions.Add(treeCol);
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(treeBorder);
        Grid.SetColumn(treeSplitter, 1);
        content.Children.Add(treeSplitter);
        Grid.SetColumn(listArea, 2);
        content.Children.Add(listArea);

        // ---------- 상태 표시줄 ----------
        status = new TextBlock { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var statusBar = new Border { Child = status, Padding = new Thickness(12, 4, 12, 5), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Theme.Res("CardStrokeColorDefaultBrush") };

        // ---------- 조립 ----------
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(tabs);
        Grid.SetRow(nav, 1); root.Children.Add(nav);
        Grid.SetRow(content, 2); root.Children.Add(content);
        Grid.SetRow(statusBar, 3); root.Children.Add(statusBar);

        frame = new Border
        {
            Child = root,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Theme.Res("LayerFillColorDefaultBrush"),
            BorderBrush = Theme.Res("CardStrokeColorDefaultBrush"),
        };
        Content = frame;

        AddHandler(PointerPressedEvent, new PointerEventHandler((s, e) => Activated?.Invoke(this)), true);
        // 미리보기를 띄운 칸: 선택 항목에서 멀어지거나 경계로 가면 옆 칸 미리보기가 흐려지고, 돌아오면 다시 또렷하게.
        // 칸을 벗어나면 투명. 미리보기가 떠 있는 칸에 마우스가 들어와 움직이면 완전히 지움
        AddHandler(PointerExitedEvent, new PointerEventHandler((s, e) =>
        {
            var p = e.GetCurrentPoint(this).Position;
            if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) Host?.PreviewPaneFor(this)?.SetPreviewOpacity(0);
        }), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler((s, e) =>
        {
            if (previewShown) HidePreview();
            FadePreviewByPointer(e.GetCurrentPoint(this).Position);
        }), true);
        AddHandler(KeyDownEvent, new KeyEventHandler(OnPaneKeyDown), true);

        // ---------- 저장된 탭 복원 ----------
        if (save != null)
        {
            treeOn = save.Tree;
            foreach (var t in save.Tabs) AddTab(string.IsNullOrEmpty(t.Path) ? defaultPath : t.Path, false, t.Sort, t.Desc, Math.Clamp(t.View, 0, 10));
        }
        if (tabs.TabItems.Count == 0) AddTab(defaultPath, false);
        ApplyTreeVisibility();
        tabs.SelectedIndex = Math.Clamp(save?.Sel ?? 0, 0, tabs.TabItems.Count - 1);
        SetActive(false);
    }

    // ================= 보기 템플릿 =================
    const string NS = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"";
    static string Icon(int px, int glyph) =>
        $"<Grid Width=\"{px}\" Height=\"{px}\" Opacity=\"{{Binding CutOpacity}}\"><FontIcon Glyph=\"{{Binding Glyph}}\" Foreground=\"{{Binding IconBrush}}\" Opacity=\"{{Binding GlyphOpacity}}\" FontSize=\"{glyph}\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/><Image Source=\"{{Binding Thumb}}\" Width=\"{px}\" Height=\"{px}\" Stretch=\"Uniform\"/></Grid>";

    static string TemplateXaml(int v) => v switch
    {
        0 => $@"<DataTemplate {NS}><Grid Height=""30"" ColumnSpacing=""10"">
  <Grid.ColumnDefinitions><ColumnDefinition Width=""*""/><ColumnDefinition Width=""150""/><ColumnDefinition Width=""120""/><ColumnDefinition Width=""90""/></Grid.ColumnDefinitions>
  <Grid ColumnSpacing=""8""><Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
    {Icon(18, 16)}
    <TextBlock Grid.Column=""1"" Text=""{{Binding Name}}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""/></Grid>
  <TextBlock Grid.Column=""1"" Text=""{{Binding DateText}}"" Opacity=""0.7"" FontSize=""13"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""/>
  <Border Grid.Column=""2"" Background=""{{Binding LocBrush}}"" CornerRadius=""3"" Padding=""6,0,6,0"" Margin=""-6,3,0,3""><TextBlock Text=""{{Binding TypeOrLocation}}"" Opacity=""0.75"" FontSize=""13"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""/></Border>
  <TextBlock Grid.Column=""3"" Text=""{{Binding SizeText}}"" Opacity=""0.7"" FontSize=""13"" HorizontalAlignment=""Right"" VerticalAlignment=""Center""/>
</Grid></DataTemplate>",
        1 or 4 => $@"<DataTemplate {NS}><Grid Width=""{(v == 1 ? 240 : 190)}"" Height=""28"" ColumnSpacing=""8"" Padding=""6,0,6,0"">
  <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
  {Icon(18, 16)}
  <TextBlock Grid.Column=""1"" Text=""{{Binding Name}}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""/>
</Grid></DataTemplate>",
        2 => $@"<DataTemplate {NS}><Grid Height=""58"" ColumnSpacing=""12"">
  <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/><ColumnDefinition Width=""Auto""/></Grid.ColumnDefinitions>
  {Icon(44, 34)}
  <StackPanel Grid.Column=""1"" VerticalAlignment=""Center"" Spacing=""2"">
    <TextBlock Text=""{{Binding Name}}"" TextTrimming=""CharacterEllipsis""/>
    <Border Background=""{{Binding LocBrush}}"" CornerRadius=""3"" Padding=""4,0,4,1"" Margin=""-4,0,0,0"" HorizontalAlignment=""Left""><TextBlock Text=""{{Binding SubText}}"" FontSize=""12"" Opacity=""0.7"" TextTrimming=""CharacterEllipsis""/></Border>
  </StackPanel>
  <StackPanel Grid.Column=""2"" VerticalAlignment=""Center"" Spacing=""2"">
    <TextBlock Text=""{{Binding DateText}}"" FontSize=""12"" Opacity=""0.7"" HorizontalAlignment=""Right""/>
    <TextBlock Text=""{{Binding SizeText}}"" FontSize=""12"" Opacity=""0.7"" HorizontalAlignment=""Right""/>
  </StackPanel>
</Grid></DataTemplate>",
        3 => $@"<DataTemplate {NS}><Grid Width=""250"" Height=""76"" ColumnSpacing=""10"" Padding=""8,0,8,0"">
  <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
  {Icon(56, 44)}
  <StackPanel Grid.Column=""1"" VerticalAlignment=""Center"" Spacing=""1"">
    <TextBlock Text=""{{Binding Name}}"" TextTrimming=""CharacterEllipsis""/>
    <Border Background=""{{Binding LocBrush}}"" CornerRadius=""3"" Padding=""4,0,4,1"" Margin=""-4,0,0,0"" HorizontalAlignment=""Left""><TextBlock Text=""{{Binding SubText}}"" FontSize=""12"" Opacity=""0.7"" TextTrimming=""CharacterEllipsis""/></Border>
    <TextBlock Text=""{{Binding SizeText}}"" FontSize=""12"" Opacity=""0.65""/>
  </StackPanel>
</Grid></DataTemplate>",
        DriveView => $@"<DataTemplate {NS}><Grid Width=""320"" Height=""76"" ColumnSpacing=""12"" Padding=""10,6,10,6"">
  <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
  {Icon(DriveIconPx, 40)}
  <StackPanel Grid.Column=""1"" VerticalAlignment=""Center"" Spacing=""4"">
    <TextBlock Text=""{{Binding Name}}"" TextTrimming=""CharacterEllipsis""/>
    <Grid Width=""{FileItem.BarWidth}"" Height=""6"" HorizontalAlignment=""Left"" Background=""{{Binding TrackBrush}}"" Visibility=""{{Binding BarVis}}"">
      <Border Width=""{{Binding UsedBarWidth}}"" HorizontalAlignment=""Left"" Background=""{{Binding BarBrush}}""/>
    </Grid>
    <TextBlock Text=""{{Binding CapacityText}}"" FontSize=""12"" Opacity=""0.65"" TextTrimming=""CharacterEllipsis""/>
  </StackPanel>
</Grid></DataTemplate>",
        _ => IconsTemplate(ThumbPx[v], ThumbPx[v] + 36),
    };
    static string IconsTemplate(int px, int w) => $@"<DataTemplate {NS}><StackPanel Width=""{w}"" Padding=""4,8,4,8"" Spacing=""6"">
  <Grid HorizontalAlignment=""Center"">{Icon(px, px * 4 / 5)}</Grid>
  <TextBlock Text=""{{Binding Name}}"" FontSize=""12"" TextAlignment=""Center"" TextWrapping=""Wrap"" MaxLines=""2"" TextTrimming=""CharacterEllipsis""/>
</StackPanel></DataTemplate>";

    // ================= helpers =================
    static Button IconBtn(string glyph, string tip)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Background = Theme.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 8, 9, 8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, tip);
        return b;
    }
    // ================= 좁은 칸 툴바 (정렬·보기 풀다운) =================
    DropDownButton CompactDrop(string glyph, string text, Action<MenuFlyout> build)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
        if (text.Length > 0) sp.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var menu = new MenuFlyout();
        menu.Opening += (s, e) => build(menu);
        return new DropDownButton
        {
            Content = sp, Flyout = menu, FontSize = 12, Padding = new Thickness(8, 3, 6, 4), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.Transparent, BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed,
        };
    }

    void BuildSortMenu(MenuFlyout m)
    {
        m.Items.Clear();
        var t = Cur; if (t == null) return;
        foreach (var (key, label) in Sorts)
        {
            var it = new RadioMenuFlyoutItem { Text = key switch { "name" => "이름", "date" => "수정한 날짜", "type" => "유형", _ => "크기" }, GroupName = "sortKey", IsChecked = t.SortKey == key };
            var k = key;
            it.Click += (s, e) => { if (Cur is { } c && c.SortKey != k) SetSort(k); };
            m.Items.Add(it);
        }
        m.Items.Add(new MenuFlyoutSeparator());
        foreach (var (desc, label) in new[] { (false, "오름차순"), (true, "내림차순") })
        {
            var it = new RadioMenuFlyoutItem { Text = label, GroupName = "sortDir", IsChecked = t.Desc == desc };
            var d = desc;
            it.Click += (s, e) => { if (Cur is { } c && c.Desc != d) SetSort(c.SortKey); };   // 같은 키를 다시 누르면 방향이 바뀜
            m.Items.Add(it);
        }
    }

    /// <summary>탐색기 보기 메뉴처럼 큰 것부터</summary>
    void BuildViewMenu(MenuFlyout m)
    {
        m.Items.Clear();
        var t = Cur; if (t == null) return;
        for (int v = ViewNames.Length - 1; v >= 0; v--)
        {
            var it = new RadioMenuFlyoutItem { Text = ViewNames[v], GroupName = "view", IsChecked = t.View == v };
            int k = v;
            it.Click += (s, e) => SetView(k);
            m.Items.Add(it);
        }
    }

    /// <summary>칸이 좁아지면 단계별로 줄임. 보기 슬라이더는 최대한 남김:
    /// 1 정렬 → 풀다운, 2 보기 이름 숨김, 3 슬라이더 양옆 아이콘 숨김·폭 100, 4 슬라이더 폭 70, 5 그래도 안 되면 보기 → 풀다운</summary>
    void ApplyCompact()
    {
        if (ActualWidth <= 0) return;
        int old = compactLevel, lvl = 0;
        for (; lvl < 5; lvl++)
        {
            SetCompactLevel(lvl);
            toolbar.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (toolbar.DesiredSize.Width + 200 <= ActualWidth) break;   // 칸 글자 + 탭 하나 + 탭 추가 버튼
        }
        SetCompactLevel(lvl);
        if (lvl != old) Log.Trace($"pane {Index}: toolbar level={lvl} width={ActualWidth:0}");
    }

    void SetCompactLevel(int lvl)
    {
        compactLevel = lvl;
        var vis = (bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        sortGroup.Visibility = vis(lvl < 1);
        sortDrop.Visibility = vis(lvl >= 1);
        viewLabel.Visibility = vis(lvl < 2);
        viewGroup.Children[0].Visibility = viewGroup.Children[2].Visibility = vis(lvl < 3);
        viewSlider.Width = lvl >= 4 ? 70 : lvl >= 3 ? 100 : 130;
        viewGroup.Visibility = vis(lvl < 5);
        viewDrop.Visibility = vis(lvl >= 5);
    }

    /// <summary>"하위 폴더 항목 표시" 아이콘: 폴더 셋이 사슬로 이어진 모양 (테두리만, 글자색을 따라감)</summary>
    static PathIcon ChainedFoldersIcon()
    {
        var sb = new System.Text.StringBuilder("F0 ");
        string f(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < 3; i++)
        {
            double x = i * 13;
            // 바깥 윤곽(탭 달린 폴더) − 안쪽 = 1px 테두리
            sb.Append($"M{f(x)},1 H{f(x + 4)} L{f(x + 5.5)},3 H{f(x + 10)} V12 H{f(x)} Z ");
            sb.Append($"M{f(x + 1)},2 H{f(x + 3.5)} L{f(x + 5)},4 H{f(x + 9)} V11 H{f(x + 1)} Z ");
            // 다음 폴더로 잇는 줄
            if (i < 2)
            {
                sb.Append($"M{f(x + 10)},6.5 H{f(x + 13)} V7.5 H{f(x + 10)} Z ");
            }
        }
        var geo = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), sb.ToString().Trim());
        return new PathIcon { Data = geo, Width = 36, Height = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    static Border Sep() => new() { Width = 1, Height = 18, Margin = new Thickness(6, 0, 6, 0), Background = Theme.Res("DividerStrokeColorDefaultBrush"), VerticalAlignment = VerticalAlignment.Center };
    static void Place(Grid g, FrameworkElement el, int col) { Grid.SetColumn(el, col); g.Children.Add(el); }
    static bool IsInside<T>(DependencyObject? d) where T : class
    {
        while (d != null) { if (d is T) return true; d = VisualTreeHelper.GetParent(d); }
        return false;
    }
    static ScrollViewer? FindScroller(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroller(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }
    static bool IsDown(VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
    DispatcherTimer MakeDebounce()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        t.Tick += (s, e) => { t.Stop(); StartSearch(searchBox.Text); };
        return t;
    }

    public void SetActive(bool on)
    {
        frame.BorderBrush = on ? Theme.CustomBrush(Theme.ActiveBorderColor, Theme.Res("AccentFillColorDefaultBrush")) : Theme.CustomBrush(Theme.PaneBorderColor, Theme.Res("CardStrokeColorDefaultBrush"));
        letterBox.Background = on ? Theme.Res("AccentFillColorDefaultBrush") : Theme.Transparent;
        letterBox.BorderBrush = on ? Theme.Res("AccentFillColorDefaultBrush") : Theme.Res("ControlStrokeColorDefaultBrush");
        letter.Foreground = on ? Theme.Res("TextOnAccentFillColorPrimaryBrush") : Theme.Res("TextFillColorSecondaryBrush");
    }

    // ================= tabs =================
    void AddTab(string path, bool select, string sort = "name", bool desc = false, int view = 0)
    {
        var st = new TabState { Path = path, SortKey = sort, Desc = desc, View = view };
        st.Hist.Add(path); st.Hi = 0;
        var t = new TabViewItem { Header = Places.Display(path), Tag = st, IconSource = new FontIconSource { Glyph = "" } };
        tabs.TabItems.Add(t);
        UpdateClosable();
        if (select) tabs.SelectedItem = t;
        StateChanged?.Invoke();
    }
    void UpdateClosable()
    {
        bool can = tabs.TabItems.Count > 1;
        foreach (var o in tabs.TabItems) if (o is TabViewItem t) t.IsClosable = can;
    }

    public PaneSave GetSave()
    {
        var s = new PaneSave { Sel = Math.Max(0, tabs.SelectedIndex), Tree = treeOn, TreeWidth = treeWidth, Target = TargetIndex };
        foreach (var o in tabs.TabItems)
            if (o is TabViewItem { Tag: TabState t })
                s.Tabs.Add(new TabSave { Path = t.Path, Sort = t.SortKey, Desc = t.Desc, View = t.View });
        return s;
    }

    // ================= tree =================
    const string TreeTemplateXaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <Grid MinWidth=""150"" Height=""{Binding Content.RowHeight}"">
    <Border Visibility=""{Binding Content.RowVis}"" Background=""{Binding Content.RowBrush}"" CornerRadius=""3"" Margin=""-6,1,0,1"" Padding=""6,0,0,0""/>
    <Grid Visibility=""{Binding Content.RowVis}"" ColumnSpacing=""8"">
      <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/><ColumnDefinition Width=""Auto""/></Grid.ColumnDefinitions>
      <Grid Width=""18"" Height=""18"" VerticalAlignment=""Center"">
        <FontIcon Glyph=""{Binding Content.Glyph}"" Foreground=""{Binding Content.IconBrush}"" Opacity=""{Binding Content.GlyphOpacity}"" FontSize=""15""/>
        <Image Source=""{Binding Content.Thumb}"" Width=""18"" Height=""18""/>
      </Grid>
      <TextBlock Grid.Column=""1"" Text=""{Binding Content.Name}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center""/>
      <FontIcon Grid.Column=""2"" Glyph=""&#xE718;"" FontSize=""12"" Opacity=""{Binding Content.PinOpacity}"" Margin=""8,0,4,0"" VerticalAlignment=""Center""/>
    </Grid>
    <Border Visibility=""{Binding Content.SepVis}"" Height=""1"" Margin=""0,6,0,6"" Opacity=""0.25"" Background=""Gray"" VerticalAlignment=""Center""/>
  </Grid>
</DataTemplate>";

    const string BinPath = "::bin";

    TreeViewNode AddRoot(NavItem ni, bool expandable)
    {
        var n = new TreeViewNode { Content = ni, HasUnrealizedChildren = expandable };
        tree.RootNodes.Add(n);
        if (!ni.IsSep && !ni.Path.StartsWith("::")) _ = LoadNavIcon(ni);
        return n;
    }

    /// <summary>윈도 11 탐색 창처럼: 홈 / 즐겨찾기 고정 폴더 / 휴지통 / ─ / 내 PC</summary>
    readonly List<TreeViewNode> pinNodes = new();
    TreeViewNode? pcNode;

    /// <summary>설정이 바뀌면 내 PC 부분을 다시 읽음</summary>
    readonly List<TreeViewNode> navRootNodes = new();
    int navRootsGeneration;
    /// <summary>내 PC 아래쪽에 드라이브·휴대폰(와이파이·USB)·OneDrive 같은 위치를 탐색기처럼 따로 표시 (백그라운드에서 읽음)</summary>
    async void RefreshNavRootNodes()
    {
        int gen = ++navRootsGeneration;
        try
        {
            var roots = await Task.Run(() =>
            {
                var list = DriveInfo.GetDrives().Select(d => new Places.NavRoot(Places.DriveLabel(d.Name), d.Name, false)).ToList();
                list.AddRange(Places.VisibleNavRoots());
                list.AddRange(ShellNs.Devices().Select(d => new Places.NavRoot(d.Name, d.Path, true)));
                return list.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
            });
            if (gen != navRootsGeneration) return;
            if (tree.SelectedNode != null && navRootNodes.Contains(tree.SelectedNode)) tree.SelectedNode = null;
            foreach (var n in navRootNodes) tree.RootNodes.Remove(n);
            navRootNodes.Clear();
            // \uB9E8 \uC544\uB798 '\uC6A9\uB7C9' \uBC14\uB85C \uC704\uC5D0
            int at = pcNode != null ? tree.RootNodes.IndexOf(pcNode) : tree.RootNodes.Count;
            foreach (var r in roots)
            {
                var ni = new NavItem { Name = Settings.RootName(r.Path, r.Name), Path = r.Path, Glyph = r.IsPhone ? "\uE8EA" : "\uE753", UseFolderColor = false };
                var n = new TreeViewNode { Content = ni, HasUnrealizedChildren = true };
                tree.RootNodes.Insert(at++, n);
                navRootNodes.Add(n);
            }
        }
        catch (Exception ex) { Log.Crash("NavRootNodes", ex); }
    }

    const string RecycleBinShell = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    void OnSettingsChanged()
    {
        RefreshNavRootNodes();
        RefreshPinNodes();
        if (Cur?.Path == Places.PC) Load();
    }
    /// <summary>즐겨찾기 고정 폴더(맨 위, 접지 않고 전부) / 휴지통 / ─ / 드라이브·휴대폰·클라우드 / 용량(맨 아래)</summary>
    void BuildTree()
    {
        AddRoot(new NavItem { Name = "휴지통", Path = BinPath, Glyph = "\uE74D", UseFolderColor = false }, false);
        AddRoot(new NavItem { IsSep = true }, false);
        pcNode = AddRoot(new NavItem { Name = Places.PcName, Path = Places.PC, Glyph = "\uEB05", UseFolderColor = false }, false);
        RefreshNavRootNodes();
        RefreshPinNodes();
    }

    /// <summary>고정 목록이 바뀌면 그 부분만 갈아끼움 (트리 전체를 지우면 WinUI가 죽는 경우가 있음)</summary>
    void RefreshPinNodes()
    {
        try
        {
            Log.Trace($"pane {Index}: refresh pins ({Pins.Items.Count})");
            // 휴지통은 아래에 따로 있으므로 빼고, '왼쪽 목록에서 숨기기' 한 위치도 뺌
            var pins = (Pins.Items.Count > 0 ? Pins.Items : Places.Known.Select(k => (k.Name, k.Path)).ToList())
                .Where(p => !Places.Same(p.Path, RecycleBinShell) && !Settings.HiddenRoots.Contains(p.Path)).ToList();
            var cur = pinNodes.Select(n => ((NavItem)n.Content).Path).ToList();
            var next = pins.Select(p => p.Path).ToList();
            bool flagsSame = pinNodes.All(n => ((NavItem)n.Content).Pinned == (Pins.Items.Count > 0));
            if (cur.SequenceEqual(next, StringComparer.OrdinalIgnoreCase) && flagsSame) return;
            if (tree.SelectedNode != null && pinNodes.Contains(tree.SelectedNode)) tree.SelectedNode = null;
            foreach (var n in pinNodes) tree.RootNodes.Remove(n);
            pinNodes.Clear();
            int at = 0;
            foreach (var (name, path) in pins)
            {
                var ni = new NavItem { Name = name, Path = path, Pinned = Pins.Items.Count > 0 };
                var n = new TreeViewNode { Content = ni, HasUnrealizedChildren = true };
                tree.RootNodes.Insert(at++, n);
                pinNodes.Add(n);
                if (!path.StartsWith("::")) _ = LoadNavIcon(ni);
            }
        }
        catch (Exception ex) { Log.Crash("RefreshPinNodes", ex); }
    }

    async Task LoadNavIcon(NavItem ni)
    {
        var img = await Thumbs.Get(ni.Path, true, 16);
        if (img != null) ni.Thumb = img;
    }

    void OpenNav(NavItem ni, bool newTab)
    {
        Log.Trace($"pane {Index}: tree open {ni.Path} newTab={newTab}");
        if (ni.IsSep) return;
        if (ni.Path == BinPath) { ShellOpen("shell:RecycleBinFolder"); return; }
        if (ni.Path != Places.Home && ni.Path != Places.PC && !ShellNs.Is(ni.Path) && !Places.IsUnc(ni.Path) && !Directory.Exists(ni.Path)) { ShellOpen(ni.Path); return; }
        if (newTab) AddTab(ni.Path, true, view: Cur?.View ?? 0);
        else Navigate(ni.Path);
    }
    void ShellOpen(string target)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { status.Text = "열 수 없음: " + ex.Message; }
    }

    async void OnTreeExpanding(TreeView sender, TreeViewExpandingEventArgs a)
    {
        var n = a.Node;
        await LoadTreeChildren(n);
    }

    /// <summary>트리 노드의 하위 폴더를 아직 안 읽었으면 읽어서 붙임</summary>
    async Task LoadTreeChildren(TreeViewNode n)
    {
        if (!n.HasUnrealizedChildren || n.Content is not NavItem parent) return;
        Log.Trace($"pane {Index}: tree expand {parent.Path}");
        n.HasUnrealizedChildren = false;
        List<(string Name, string Path)> kids;
        try { kids = await RunLimited(() => Places.SubFolders(parent.Path), parent.Path); }
        catch { kids = new(); }
        foreach (var (name, p) in kids)
        {
            var ni = new NavItem { Name = name, Path = p, Pinned = Pins.IsPinned(p), InFlat = IsFlatChild(p) };
            n.Children.Add(new TreeViewNode { Content = ni, HasUnrealizedChildren = true });
            _ = LoadNavIcon(ni);
        }
    }

    /// <summary>하위 폴더 항목 표시가 켜져 있으면 그 폴더 아래 트리 줄을 같은 색으로</summary>
    string? flatRoot;
    bool IsFlatChild(string p) => flatRoot != null && !p.StartsWith("::") && p.StartsWith(flatRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    /// <summary>하위 폴더 항목 표시를 켜면 트리에서 그 폴더를 찾아 하위 폴더까지 펼침 (최대 300줄)</summary>
    Task ExpandTreeForFlat(string root) => ExpandTreeAt(root, () => Cur?.Search == FlatQuery, "flat");

    /// <summary>트리에서 root 폴더를 찾아(가장 가까운 루트부터 내려가며) 하위 폴더까지 펼침 (최대 300줄). stillOn이 false가 되면 중단</summary>
    async Task ExpandTreeAt(string root, Func<bool> stillOn, string why)
    {
        try
        {
            // 가장 가까운 루트(즐겨찾기 고정 폴더나 드라이브)에서 시작해 한 단계씩 내려감
            var node = tree.RootNodes
                .Where(n => n.Content is NavItem { IsSep: false } ni && !ni.Path.StartsWith("::")
                    && (Places.Same(ni.Path.TrimEnd('\\'), root.TrimEnd('\\')) || root.StartsWith(ni.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(n => ((NavItem)n.Content).Path.Length).FirstOrDefault();
            while (node != null && !Places.Same(((NavItem)node.Content).Path.TrimEnd('\\'), root.TrimEnd('\\')))
            {
                await LoadTreeChildren(node);
                node.IsExpanded = true;
                node = node.Children.FirstOrDefault(c => c.Content is NavItem k
                    && (Places.Same(k.Path.TrimEnd('\\'), root.TrimEnd('\\')) || root.StartsWith(k.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));
            }
            if (node == null) { Log.Trace($"pane {Index}: {why} tree node not found {root}"); return; }
            var target = node;
            int count = 0;
            var queue = new Queue<TreeViewNode>();
            queue.Enqueue(target);
            while (queue.Count > 0 && count < 300)
            {
                if (!stillOn()) return;   // 그 사이 꺼졌으면 그만
                var n = queue.Dequeue();
                await LoadTreeChildren(n);
                if (n.Children.Count == 0) continue;
                n.IsExpanded = true;
                foreach (var c in n.Children) { count++; queue.Enqueue(c); }
            }
            tree.SelectedNode = target;
            tree.UpdateLayout();
            (tree.ContainerFromNode(target) as UIElement)?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = false });
            Log.Trace($"pane {Index}: {why} tree expanded {root} rows={count}");
        }
        catch (Exception ex) { Log.Crash("ExpandTreeAt", ex); }
    }

    /// <summary>트리에서 이미 펼쳐진 root 폴더를 찾아 그 아래를 전부 접음 (새로 읽지 않음)</summary>
    void CollapseTreeAt(string root)
    {
        try
        {
            var r = root.TrimEnd('\\');
            TreeViewNode? Find(IEnumerable<TreeViewNode> nodes)
            {
                foreach (var n in nodes)
                {
                    if (n.Content is not NavItem { IsSep: false } ni || ni.Path.StartsWith("::")) continue;
                    var p = ni.Path.TrimEnd('\\');
                    if (Places.Same(p, r)) return n;
                    if (n.IsExpanded && r.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase) && Find(n.Children) is { } hit) return hit;
                }
                return null;
            }
            var node = Find(tree.RootNodes);
            if (node == null) return;
            void Fold(TreeViewNode n) { foreach (var c in n.Children) Fold(c); if (n.Children.Count > 0) n.IsExpanded = false; }
            // 즐겨찾기 고정 폴더 같은 맨 위 줄은 항상 펼쳐 두므로 그 아래 자식만 접음
            if (tree.RootNodes.Contains(node)) foreach (var c in node.Children) Fold(c);
            else Fold(node);
            Log.Trace($"pane {Index}: tree collapsed {root}");
        }
        catch (Exception ex) { Log.Crash("CollapseTreeAt", ex); }
    }

    // ================= 폴더 구조 열기 =================
    /// <summary>폴더 구조를 펼쳐 둔 폴더 (null이면 꺼짐)</summary>
    string? structRoot;
    void ToggleStruct()
    {
        var t = Cur; if (t == null) return;
        if (structRoot != null)
        {
            var r = structRoot; structRoot = null;
            Log.Trace($"pane {Index}: struct off {r}");
            if (flatRoot == null || !Places.Same(flatRoot, r)) CollapseTreeAt(r);
            structBtn.IsChecked = false;
            return;
        }
        if (!CanFlat(t)) { structBtn.IsChecked = false; status.Text = "여기서는 폴더 구조를 펼칠 수 없어요. 폴더에 들어가세요."; return; }
        structRoot = t.Path;
        structBtn.IsChecked = true;
        Log.Trace($"pane {Index}: struct on {t.Path}");
        if (!treeOn) ToggleTree();
        var root = t.Path;
        _ = ExpandTreeAt(root, () => structRoot != null && Places.Same(structRoot, root), "struct");
    }

    void UpdateTreeFlat()
    {
        var t = Cur;
        var prev = flatRoot;
        flatRoot = t != null && t.Search == FlatQuery ? t.Path : null;
        // 새로 켜졌으면(버튼·Ctrl+B·주소줄 > 메뉴 어느 쪽이든) 트리에서 그 폴더를 펼쳐 보여 줌
        if (flatRoot != null && (prev == null || !Places.Same(prev, flatRoot))) _ = ExpandTreeForFlat(flatRoot);
        // 꺼졌으면 펼쳤던 트리를 다시 접음 (폴더 구조 열기로 같은 폴더를 펼쳐 둔 경우는 그대로)
        if (prev != null && (flatRoot == null || !Places.Same(prev, flatRoot)) && (structRoot == null || !Places.Same(structRoot, prev)))
            CollapseTreeAt(prev);
        void Walk(IEnumerable<TreeViewNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Content is NavItem { IsSep: false } ni) ni.InFlat = IsFlatChild(ni.Path);
                Walk(n.Children);
            }
        }
        Walk(tree.RootNodes);
    }

    /// <summary>설정에서 트리 줄 간격을 바꾸면 펼친 줄 전부 바로 다시 그림</summary>
    public void ApplyTreeRowHeight()
    {
        void Walk(IEnumerable<TreeViewNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Content is NavItem ni) ni.RaiseRowHeight();
                Walk(n.Children);
            }
        }
        Walk(tree.RootNodes);
    }

    void OnTreeRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        Log.Trace($"pane {Index}: tree right-click");
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TreeViewNode tn || tn.Content is not NavItem ni || ni.IsSep) return;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action run, bool enabled = true)
        {
            var it = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            it.Click += (s, a) => run();
            menu.Items.Add(it);
        }
        Add("열기", "\uE8E5", () => OpenNav(ni, false));
        Add("새 탭에서 열기", "\uE710", () => OpenNav(ni, true), !ni.Path.StartsWith("::") || ni.Path == Places.PC || ni.Path == Places.Home);
        bool real = !ni.Path.StartsWith("::");
        if (real && !ShellNs.Is(ni.Path) && Directory.Exists(ni.Path))
            Add("새 폴더", "", () => NewFolder(ni.Path, tn));
        if (real && !ShellNs.Is(ni.Path) && Directory.Exists(ni.Path))
            Add("용량 그래프", "", () => SpaceWindow.Open(ni.Path, this));
        if (Places.NavRoots().Any(r => Places.Same(r.Path, ni.Path)) || ShellNs.Is(ni.Path))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("왼쪽 목록에서 숨기기", "\uED1A", () => { Settings.HiddenRoots.Add(ni.Path); App.Main?.Save(); Settings.Raise(); });
            Add("휴대폰·위치 관리…", "\uE713", () => Host?.ManageRoots());
        }
        if (real)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (Pins.IsPinned(ni.Path)) Add("즐겨찾기에서 고정 해제", "\uE77A", () => _ = DoPin(new[] { ni.Path }, false));
            else Add("즐겨찾기에 고정", "\uE718", () => _ = DoPin(new[] { ni.Path }, true));
        }
        if (CanDeleteNode(tn))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("이름 바꾸기", "\uE8AC", () => BeginTreeRename(tn));
            Add("삭제 (휴지통으로)", "\uE74D", () => _ = DeleteTreeNode(tn));
        }
        menu.ShowAt((FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource));
        e.Handled = true;
    }

    // ================= 폴더 트리에서 삭제 =================
    /// <summary>트리 맨 위 항목(즐겨찾기·드라이브·기기)은 제외, 그 아래 실제 폴더만 삭제 가능</summary>
    bool CanDeleteNode(TreeViewNode n) =>
        !tree.RootNodes.Contains(n) && n.Content is NavItem { IsSep: false } ni
        && !ni.Path.StartsWith("::") && !ShellNs.Is(ni.Path) && !Places.IsDriveRoot(ni.Path) && Directory.Exists(ni.Path);

    /// <summary>폴더를 휴지통으로 (영구 삭제는 트리에서 지원하지 않음)</summary>
    async Task DeleteTreeNode(TreeViewNode n)
    {
        if (!CanDeleteNode(n)) { status.Text = "이 항목은 여기서 삭제할 수 없어요."; return; }
        var path = ((NavItem)n.Content).Path;
        status.Text = $"'{Places.Display(path)}'을(를) 휴지통으로 옮기는 중…";
        FileOps.Result r;
        try { r = await FileOps.Delete(new[] { path }, false); }
        catch (Exception ex) { status.Text = "삭제하지 못했어요: " + ex.Message; Log.Crash("TreeDelete", ex); return; }
        Log.Trace($"pane {Index}: tree delete {path} result={r}");
        if (Directory.Exists(path)) { status.Text = "삭제하지 않았어요."; return; }
        n.Parent?.Children.Remove(n);
        var parent = FileOps.ParentOf(path);
        if (Cur is { } t && (Places.Same(t.Path, path) || t.Path.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            Navigate(parent);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent };
        if (Host != null) Host.RefreshFolders(folders); else Load();
        status.Text = $"'{Places.Display(path)}'을(를) 휴지통으로 옮겼어요.";
    }

    // ================= 즐겨찾기 고정 =================
    List<string> PinTargets()
    {
        var sel = ActiveView.SelectedItems.OfType<FileItem>().Where(f => f.IsFolder && !f.IsDrive).Select(f => f.Path).ToList();
        if (sel.Count > 0) return sel;
        var t = Cur;
        if (t != null && t.Path != Places.Home && t.Path != Places.PC) return new List<string> { t.Path };
        return new List<string>();
    }
    void UpdatePinBtn()
    {
        var targets = PinTargets();
        bool allPinned = targets.Count > 0 && targets.All(Pins.IsPinned);
        pinBtn.IsEnabled = targets.Count > 0;
        ((FontIcon)pinBtn.Content).Glyph = allPinned ? "\uE77A" : "\uE718";
        ToolTipService.SetToolTip(pinBtn, targets.Count == 0 ? "고정할 폴더를 선택하세요"
            : allPinned ? $"즐겨찾기에서 고정 해제 ({(targets.Count == 1 ? Places.Display(targets[0]) : targets.Count + "개 폴더")})"
            : $"즐겨찾기에 고정 ({(targets.Count == 1 ? Places.Display(targets[0]) : targets.Count + "개 폴더")})");
    }
    void TogglePinSelected()
    {
        var targets = PinTargets();
        if (targets.Count == 0) return;
        bool unpin = targets.All(Pins.IsPinned);
        _ = DoPin(targets, !unpin);
    }
    async Task DoPin(IEnumerable<string> paths, bool pin)
    {
        var list = paths.ToList();
        Log.Trace($"pane {Index}: pin={pin} {string.Join(" | ", list)}");
        status.Text = pin ? "즐겨찾기에 고정하는 중…" : "고정 해제하는 중…";
        try
        {
            foreach (var p in list)
            {
                if (pin && !Pins.IsPinned(p)) await Pins.Pin(p);
                else if (!pin && Pins.IsPinned(p)) await Pins.Unpin(p);
            }
            status.Text = (list.Count == 1 ? $"'{Places.Display(list[0])}'" : $"{list.Count}개 폴더") + (pin ? "을(를) 즐겨찾기에 고정했어요. 윈도 탐색기에도 같이 보여요." : " 고정을 해제했어요.");
        }
        catch (Exception ex) { status.Text = "고정하지 못했어요: " + ex.Message; Log.Crash("Pin", ex); }
    }

    void ToggleTree() { treeOn = !treeOn; ApplyTreeVisibility(); StateChanged?.Invoke(); }
    void ApplyTreeVisibility()
    {
        UpdateTreeWidth();
        treeBorder.Visibility = treeSplitter.Visibility = treeOn ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>트리 너비를 칸 너비에 맞춰 제한 (트리 최소 80 · 목록 최소 120)</summary>
    double ClampTreeWidth(double width)
    {
        double avail = Math.Max(0, fileContent.ActualWidth - 6);
        double min = Math.Min(80, avail / 3);
        double max = avail - Math.Min(120, avail / 2);
        return Math.Clamp(width, min, max);
    }

    void UpdateTreeWidth()
    {
        double w = treeOn ? ClampTreeWidth(treeWidth) : 0;
        if (treeCol.Width.Value != w) treeCol.Width = new GridLength(w);
    }

    // ================= address bar =================
    void BeginEdit()
    {
        var t = Cur; if (t == null) return;
        addrBox.Text = t.Path == Places.PC ? Places.PcName : t.Path == Places.Home ? "홈" : t.Path;
        crumbs.Visibility = Visibility.Collapsed;
        addrBox.Visibility = Visibility.Visible;
        addrBox.Focus(FocusState.Programmatic);
        addrBox.SelectAll();
    }
    void EndEdit()
    {
        if (addrBox.Visibility != Visibility.Visible) return;
        addrBox.Visibility = Visibility.Collapsed;
        crumbs.Visibility = Visibility.Visible;
    }

    // ================= navigation =================
    void BuildCrumbs()
    {
        crumbPanel.Children.Clear();
        foreach (var (name, p) in crumbItems)
        {
            if (p == Places.PC && crumbItems.Count > 1) continue; // 맨 앞 "용량"은 빼고 드라이브부터
            var b = new Button { Content = name, Padding = new Thickness(6, 3, 6, 4), MinWidth = 0, Background = Theme.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (s, e) => Navigate(p);
            crumbPanel.Children.Add(b);
            var c = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(4, 7, 4, 7), MinWidth = 0, Background = Theme.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(c, "하위 폴더 · 하위 폴더 항목 표시");
            c.Click += (s, e) => ShowCrumbMenu(c, p);
            crumbPanel.Children.Add(c);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => crumbs.ChangeView(crumbs.ScrollableWidth, null, null, true));
    }

    /// <summary>주소줄 ">" 메뉴: 맨 위 "하위 폴더 항목 표시"(어도비 브리지 방식), 아래 하위 폴더 목록</summary>
    async void ShowCrumbMenu(FrameworkElement anchor, string p)
    {
        var t = Cur; if (t == null) return;
        List<FileItem> subs;
        try { subs = (await RunLimited(() => Places.List(p), p)).Where(f => f.IsFolder || f.IsDrive).ToList(); }
        catch (Exception ex) { Log.Trace($"pane {Index}: crumb menu {p}: {ex.Message}"); subs = new(); }
        subs.Sort((a, b) => Places.NaturalCompare(a.Name, b.Name));
        var fly = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        bool canFlat = p != Places.PC && p != Places.Home && !ShellNs.Is(p) && !p.StartsWith("::");
        if (canFlat)
        {
            bool on = t.Search == FlatQuery && Places.Same(t.Path, p);
            var mi = new ToggleMenuFlyoutItem { Text = "하위 폴더 항목 표시", IsChecked = on, KeyboardAcceleratorTextOverride = "Ctrl+B" };
            mi.Click += (s, e) => { if (on) StartSearch(""); else { foldersOnlyBtn.IsChecked = false; Navigate(p, search: FlatQuery); } };
            fly.Items.Add(mi);
            if (subs.Count > 0) fly.Items.Add(new MenuFlyoutSeparator());
        }
        const int max = 300;
        foreach (var f in subs.Take(max))
        {
            var fp = f.Path;
            var it = new MenuFlyoutItem { Text = f.Name, Icon = new FontIcon { Glyph = f.IsDrive ? "" : "" } };
            it.Click += (s, e) => Navigate(fp);
            fly.Items.Add(it);
        }
        if (subs.Count > max) fly.Items.Add(new MenuFlyoutItem { Text = $"… 외 {subs.Count - max}개", IsEnabled = false });
        if (fly.Items.Count == 0) fly.Items.Add(new MenuFlyoutItem { Text = "하위 폴더 없음", IsEnabled = false });
        fly.ShowAt(anchor);
    }

    public void Navigate(string path, bool push = true, string search = "")
    {
        Log.Trace($"pane {Index}: navigate {path}");
        var t = Cur; if (t == null) return;
        if (push)
        {
            if (t.Hi < t.Hist.Count - 1) t.Hist.RemoveRange(t.Hi + 1, t.Hist.Count - t.Hi - 1);
            if (t.Hist.Count == 0 || !Places.Same(t.Hist[^1], path)) t.Hist.Add(path);
            t.Hi = t.Hist.Count - 1;
        }
        t.Path = path;
        t.Search = search;
        searchBox.Text = "";
        if (search == FlatQuery) Log.Trace($"pane {Index}: flat on {path}");
        Load();
        StateChanged?.Invoke();
    }
    void HistGo(int d)
    {
        var t = Cur; if (t == null) return;
        int k = t.Hi + d; if (k < 0 || k >= t.Hist.Count) return;
        t.Hi = k; t.Path = t.Hist[k]; t.Search = ""; searchBox.Text = ""; Load(); StateChanged?.Invoke();
    }
    void GoUp()
    {
        var t = Cur; if (t == null) return;
        if (t.Search.Length > 0) { searchBox.Text = ""; StartSearch(""); return; }
        var p = Places.Parent(t.Path);
        if (p != null) Navigate(p);
    }
    async void Open(FileItem fi)
    {
        Log.Trace($"pane {Index}: open {fi.Path}");
        if (fi.IsFolder) { Navigate(fi.Path); return; }
        if (ShellNs.Is(fi.Path))
        {
            status.Text = $"'{fi.Name}' 여는 중… (기기에서 복사해 오는 중)";
            try { await ShellNs.Open(Cur?.Path ?? Places.PC, fi.Path); } catch (Exception ex) { status.Text = "열 수 없음: " + ex.Message; }
            return;
        }
        if (fi.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = await Shortcuts.Target(fi.Path);
            if (target != null && Directory.Exists(target)) { Navigate(target); return; }
        }
        try { Process.Start(new ProcessStartInfo(fi.Path) { UseShellExecute = true }); }
        catch (Exception ex) { status.Text = $"열 수 없음: {ex.Message}"; }
    }

    void OnPaneKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (addrBox.Visibility == Visibility.Visible) return;
        bool alt = IsDown(VirtualKey.Menu), ctrl = IsDown(VirtualKey.Control), shift = IsDown(VirtualKey.Shift);
        if (alt && e.Key == VirtualKey.Left) { HistGo(-1); e.Handled = true; }
        else if (alt && e.Key == VirtualKey.Right) { HistGo(1); e.Handled = true; }
        else if (alt && e.Key == VirtualKey.Up) { GoUp(); e.Handled = true; }
        else if (ctrl && shift && e.Key == VirtualKey.N) { NewFolder(); e.Handled = true; }
        else if (ctrl && !shift && e.Key == VirtualKey.F) { searchBox.Focus(FocusState.Programmatic); e.Handled = true; }
        else if (ctrl && !shift && e.Key == VirtualKey.L) { BeginEdit(); e.Handled = true; }
        else if (!ctrl && !alt && e.Key == VirtualKey.F4) { BeginEdit(); e.Handled = true; }
        else if (IsInside<TextBox>(e.OriginalSource as DependencyObject) || IsInside<AutoSuggestBox>(e.OriginalSource as DependencyObject)) return;
        else if (IsInside<TreeView>(e.OriginalSource as DependencyObject) && !ctrl && !alt && !shift && e.Key == VirtualKey.F2)
        { if (tree.SelectedNode is { } rn) BeginTreeRename(rn); e.Handled = true; }
        else if (e.Key == VirtualKey.Application && !alt && !IsInside<TreeView>(e.OriginalSource as DependencyObject)) { ShowAppMenu(ActiveView.SelectedItems.Count > 0, null, null); e.Handled = true; }
        else if (shift && e.Key == VirtualKey.F10 && !alt && !IsInside<TreeView>(e.OriginalSource as DependencyObject)) { ShowShellMenu(ActiveView.SelectedItems.Count > 0); e.Handled = true; }
        else if (!ctrl && !alt && !shift && e.Key == VirtualKey.F2) { if (ActiveView.SelectedItem is FileItem rf) Rename(rf); e.Handled = true; }
        else if (ctrl && !shift && !alt && e.Key == VirtualKey.B) { ToggleFlat(); e.Handled = true; }
        else if (ctrl && shift && !alt && e.Key == VirtualKey.C) { CopyAsPath(); e.Handled = true; }
        else if (alt && !ctrl && e.Key == VirtualKey.Enter) { ShowProperties(); e.Handled = true; }
        else if (!ctrl && !alt && e.Key == VirtualKey.Delete)
        {
            if (IsInside<TreeView>(e.OriginalSource as DependencyObject)) { if (!shift && tree.SelectedNode is { } sn) _ = DeleteTreeNode(sn); }
            else _ = DeleteSelected(shift);
            e.Handled = true;
        }
        else if (!ctrl && !alt && !shift && e.Key == VirtualKey.F5) { Load(); e.Handled = true; }   // 탐색기처럼 새로 고침
        else if (ctrl && !shift && !alt && e.Key == VirtualKey.C) { ClipSet(false); e.Handled = true; }
        else if (ctrl && !shift && !alt && e.Key == VirtualKey.X) { ClipSet(true); e.Handled = true; }
        else if (ctrl && !shift && !alt && e.Key == VirtualKey.V) { _ = Paste(); e.Handled = true; }
    }

    // ================= 복사·이동 =================
    /// <summary>복사·이동할 수 있는 선택 항목 (드라이브·기기 자체는 제외)</summary>
    List<string> SelectedPaths() =>
        ActiveView.SelectedItems.OfType<FileItem>().Where(f => !f.IsDrive && !f.IsDevice).Select(f => f.Path).ToList();

    /// <summary>붙여 넣거나 놓을 수 있는 실제 폴더 (홈·내 PC는 안 됨)</summary>
    public string? CurrentFolder => Cur is { } t && t.Path != Places.Home && t.Path != Places.PC ? t.Path : null;

    public void UpdateTargetUI()
    {
        var target = Host?.TargetFor(this);
        bool fixedOn = TargetIndex >= 0 && target?.Index == TargetIndex;
        string l = target == null ? "–" : ((char)('A' + target.Index)).ToString();
        targetLabel.Text = "→ " + l;
        targetPin.Visibility = fixedOn ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(targetBtn, target == null ? "대상 칸 없음 (2칸이나 4칸으로 나누세요)" : fixedOn ? $"대상 칸: {l} (고정)" : $"대상 칸: {l} (최근에 쓴 칸)");
        int n = SelectedPaths().Count;
        string what = n > 0 ? $"선택한 {n}개 항목을" : "선택한 항목을";
        ToolTipService.SetToolTip(copyToBtn, target == null ? "대상 칸으로 복사 (F5)" : $"{what} {l} 칸으로 복사 (F5)");
        ToolTipService.SetToolTip(moveToBtn, target == null ? "대상 칸으로 이동 (F6)" : $"{what} {l} 칸으로 이동 (F6)");
        copyToBtn.IsEnabled = moveToBtn.IsEnabled = target != null && n > 0;
        targetBtn.IsEnabled = (Host?.VisibleCount ?? 1) > 1;
    }

    void BuildTargetMenu(MenuFlyout m)
    {
        m.Items.Clear();
        int visible = Host?.VisibleCount ?? 1;
        void Add(string text, int idx)
        {
            var it = new RadioMenuFlyoutItem { Text = text, GroupName = "target", IsChecked = TargetIndex == idx };
            it.Click += (s, e) => { TargetIndex = idx; Host?.UpdateTargets(); StateChanged?.Invoke(); };
            m.Items.Add(it);
        }
        Add("자동 (최근에 쓴 칸)", -1);
        m.Items.Add(new MenuFlyoutSeparator());
        for (int i = 0; i < visible; i++)
            if (i != Index) Add($"{(char)('A' + i)} 칸으로 고정", i);
    }

    async Task TransferToTarget(bool move)
    {
        var target = Host?.TargetFor(this);
        if (target == null) { status.Text = "대상 칸이 없어요. 2칸이나 4칸으로 나누세요."; return; }
        var dest = target.CurrentFolder;
        if (dest == null) { status.Text = $"{(char)('A' + target.Index)} 칸이 홈이나 용량 화면이라서 넣을 수 없어요. 폴더를 열어 두세요."; return; }
        var paths = SelectedPaths();
        if (paths.Count == 0) { status.Text = "복사하거나 이동할 항목을 선택하세요."; return; }
        await Transfer(paths, dest, move);
    }

    /// <summary>Delete → 휴지통, Shift+Delete → 영구 삭제 (여러 개 선택 그대로)</summary>
    async Task DeleteSelected(bool permanent)
    {
        var paths = SelectedPaths();
        if (paths.Count == 0) return;
        status.Text = $"{paths.Count}개 항목 {(permanent ? "삭제" : "휴지통으로 옮기는")} 중…";
        FileOps.Result r;
        try { r = await FileOps.Delete(paths, permanent); }
        catch (Exception ex) { status.Text = "삭제하지 못했어요: " + ex.Message; Log.Crash("Delete", ex); return; }
        Log.Trace($"pane {Index}: delete {paths.Count} permanent={permanent} result={r}");
        var folders = new HashSet<string>(paths.Select(FileOps.ParentOf), StringComparer.OrdinalIgnoreCase);
        if (Host != null) Host.RefreshFolders(folders); else Load();
    }

    void ClipSet(bool cut)
    {
        var paths = SelectedPaths();
        if (paths.Count == 0) return;
        if (paths.Any(ShellNs.Is)) { status.Text = "휴대폰(USB) 안의 항목은 아직 클립보드로 못 옮겨요. F5/F6이나 끌어서 옮기세요."; return; }
        if (FileClip.Set(paths, cut)) status.Text = $"{paths.Count}개 항목을 {(cut ? "잘라냈어요" : "복사했어요")} · 원하는 곳에서 Ctrl+V";
        else status.Text = "클립보드를 쓸 수 없어요. 잠시 뒤 다시 해 보세요.";
    }

    async Task Paste()
    {
        var dest = CurrentFolder;
        if (dest == null) { status.Text = "여기에는 붙여 넣을 수 없어요. 폴더에 들어가세요."; return; }
        var c = FileClip.Get();
        if (c == null || c.Value.Paths.Count == 0) { status.Text = "클립보드에 파일이 없어요."; return; }
        var (paths, move) = c.Value;
        var r = await Transfer(paths, dest, move);
        if (move && r == FileOps.Result.Done) FileClip.ClearAfterMove();
    }

    async Task<FileOps.Result> Transfer(List<string> paths, string dest, bool move)
    {
        string verb = move ? "이동" : "복사";
        status.Text = $"{paths.Count}개 항목 {verb} 중…";
        FileOps.Result r;
        try { r = await FileOps.Run(paths, dest, move); }
        catch (Exception ex) { status.Text = $"{verb}하지 못했어요: {ex.Message}"; Log.Crash("Transfer", ex); return FileOps.Result.Cancelled; }
        Log.Trace($"pane {Index}: transfer {verb} result={r}");
        if (r == FileOps.Result.Nothing) { status.Text = move ? "같은 폴더라서 옮길 게 없어요." : "복사할 수 없는 위치예요."; return r; }
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dest };
        if (move) foreach (var p in paths) folders.Add(FileOps.ParentOf(p));
        Host?.RefreshFolders(folders, dest, paths.Select(p => Path.GetFileName(p.TrimEnd('\\'))));
        return r;
    }

    /// <summary>복사·이동이 끝나면 그 폴더를 보고 있던 칸을 새로 읽음</summary>
    /// <summary>폴더를 이 칸에 열고 name 항목을 선택 (용량 그래프의 "칸에서 보기")</summary>
    public void Reveal(string folder, string? name)
    {
        if (name != null) selectAfterLoad = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        Navigate(folder);
    }

    public void ReloadIfShowing(ICollection<string> folders, string? selectIn, IEnumerable<string>? names)
    {
        var t = Cur; if (t == null) return;
        bool hit = folders.Any(f => Places.Same(f.TrimEnd('\\'), t.Path.TrimEnd('\\')))
            || t.Search.Length > 0 && folders.Any(f => (f.TrimEnd('\\') + "\\").StartsWith(t.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        if (!hit) return;
        if (selectIn != null && names != null && Places.Same(selectIn.TrimEnd('\\'), t.Path.TrimEnd('\\')))
            selectAfterLoad = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        Load();
    }

    public void RefreshCut()
    {
        foreach (var f in shown) f.IsCut = FileClip.IsCut(f.Path);
    }

    // ================= 끌어서 놓기 =================
    const string DragFormat = "QuadExplorerDrag";
    /// <summary>이 앱 안에서 끌고 있는 항목 (칸 사이 끌기는 StorageItem 변환 없이 바로)</summary>
    static List<string> dragPaths = new();

    void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var paths = e.Items.OfType<FileItem>().Where(f => !f.IsDrive && !f.IsDevice).Select(f => f.Path).ToList();
        if (paths.Count == 0) { e.Cancel = true; return; }
        Log.Trace($"pane {Index}: drag start {paths.Count}");
        dragPaths = paths;
        dragBmp = null;
        _ = LoadDragBmp(paths[0], (int)Math.Round(DragImagePx * (XamlRoot?.RasterizationScale ?? 1)), ++dragGen);
        e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy | Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        e.Data.SetData(DragFormat, Index.ToString());
        // 탐색기·다른 앱으로 놓을 수 있게 실제 파일 목록도 (휴대폰 안 항목은 앱 안에서만).
        // 끄는 순간 만들면 파일 수만큼 UI가 멈추므로, 바깥 앱이 실제로 달라고 할 때만 백그라운드에서 만듦 (칸끼리는 dragPaths로 바로)
        var real = paths.Where(p => !ShellNs.Is(p)).ToList();
        if (real.Count == 0) return;
        e.Data.SetDataProvider(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems, req =>
        {
            var def = req.GetDeferral();
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = new List<IStorageItem>();
                    foreach (var p in real)
                    {
                        try { res.Add(Directory.Exists(p) ? await StorageFolder.GetFolderFromPathAsync(p) : await StorageFile.GetFileFromPathAsync(p)); }
                        catch (Exception ex) { Log.Trace($"drag item skip {p}: {ex.Message}"); }
                    }
                    req.SetData(res);
                    Log.Trace($"drag data for other app: {res.Count}");
                }
                catch (Exception ex) { Log.Crash("DragData", ex); }
                finally { def.Complete(); }
            });
        });
    }

    // ---------- 끄는 동안 보이는 것: 작은 그림 + 놓을 폴더 강조 ----------
    const int DragImagePx = 48;
    static Windows.Graphics.Imaging.SoftwareBitmap? dragBmp;
    static int dragGen;
    static Control? dropHl;

    static async Task LoadDragBmp(string path, int px, int gen)
    {
        var b = await Thumbs.GetDragBitmap(path, px);
        if (gen == dragGen) dragBmp = b;
    }

    /// <summary>끄는 그림이 놓을 곳을 가리지 않게: 큰 칸 그림 대신 작은 반투명 그림을 커서 오른쪽 아래로 비켜 둠</summary>
    static void SetDragVisual(DragEventArgs e)
    {
        try
        {
            if (dragBmp is { } b) e.DragUIOverride.SetContentFromSoftwareBitmap(b, new Windows.Foundation.Point(-14, -18));
            else e.DragUIOverride.IsContentVisible = false;
        }
        catch (Exception ex) { DragLog($"drag visual: {ex.GetType().Name} {ex.Message}"); }
    }

    /// <summary>커서 아래 놓일 폴더(목록 칸·트리 줄)에 테두리와 옅은 강조색</summary>
    static void SetDropHighlight(Control? c)
    {
        if (ReferenceEquals(c, dropHl)) return;
        if (dropHl != null)
        {
            dropHl.ClearValue(Control.BorderBrushProperty);
            dropHl.ClearValue(Control.BorderThicknessProperty);
            dropHl.ClearValue(Control.BackgroundProperty);
        }
        dropHl = c;
        if (c != null)
        {
            c.BorderBrush = new SolidColorBrush(MarqueeColor(0xFF));
            c.BorderThickness = new Thickness(2);
            c.Background = new SolidColorBrush(MarqueeColor(0x50));
        }
    }

    static Control? DropContainer(object? src)
    {
        for (var d = src as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is SelectorItem or TreeViewItem) return (Control)d;
        return null;
    }

    void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        HideDropZone();
        SetDropHighlight(null);
        dragBmp = null;
        Log.Trace($"pane {Index}: drag done {e.DropResult}");
        // 탐색기 같은 바깥으로 이동했으면 원래 폴더를 새로 읽음
        if (e.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move && Cur is { } t)
            Host?.RefreshFolders(new[] { t.Path });
        dragPaths = new();
    }

    /// <summary>놓을 폴더: 폴더 위면 그 폴더, 아니면 지금 폴더</summary>
    string? DropDest(object? src)
    {
        // 전용 영역은 항상 현재 폴더. 상속된 DataContext를 대상으로 해석하지 않는다.
        for (var d = src as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, dropZone)) return CurrentFolder;
        object? dc = null;
        for (var d = src as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
        {
            // 컨테이너 자체가 잡힌 경우: 트리 줄은 NodeFromContainer, 목록 칸은 Content로 항목을 얻음
            if (d is TreeViewItem tvi && tree.NodeFromContainer(tvi) is { } node) { dc = node; break; }
            if (d is SelectorItem { Content: FileItem sf }) { dc = sf; break; }
            if (d is FrameworkElement fe && fe.DataContext is FileItem or TreeViewNode)
            { dc = fe.DataContext; break; }
        }
        if (dc is FileItem { IsFolder: true } fi) return fi.Path;
        if (dc is TreeViewNode { Content: NavItem ni }) return ni.IsSep || ni.Path.StartsWith("::") && !ShellNs.Is(ni.Path) ? null : ni.Path;
        if (IsInside<TreeView>(src as DependencyObject)) return null;
        return CurrentFolder;
    }

    void HideDropZone() => dropZone.Visibility = Visibility.Collapsed;

    void ShowDropZone(bool copy)
    {
        if (CurrentFolder is not { } folder) { HideDropZone(); return; }
        // DragOver는 마우스가 움직일 때마다 계속 오므로 바뀐 것만 고침
        var action = copy ? "이 폴더로 복사 · Ctrl" : "이 폴더로 이동 · Ctrl을 누르면 복사";
        if (dropAction.Text != action) dropAction.Text = action;
        if (dropPath.Text != folder) { dropPath.Text = folder; ToolTipService.SetToolTip(dropZone, folder); }
        if (dropZone.Visibility != Visibility.Visible) dropZone.Visibility = Visibility.Visible;
    }

    static string lastDragLog = "";
    static void DragLog(string s) { if (s != lastDragLog) { lastDragLog = s; Log.Trace(s); } }

    /// <summary>커서 바로 아래 요소. 끌기 이벤트의 OriginalSource는 핸들러를 단 TreeView·목록 영역 자체로 오는 경우가 있어서 위치로 직접 찾음</summary>
    object? HitSource(DragEventArgs e, object sender)
    {
        try
        {
            if (sender is UIElement scope)
            {
                // 겹친 요소 전부(부모 포함) 중 목록 칸·트리 줄·놓기 영역을 우선. 강조 바탕 등으로 바깥 Grid가 먼저 잡혀도 흔들리지 않게
                UIElement? first = null;
                foreach (var el in VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(null), scope))
                {
                    first ??= el;
                    if (el is SelectorItem or TreeViewItem || ReferenceEquals(el, dropZone)) return el;
                }
                if (first != null) return first;
            }
        }
        catch (Exception ex) { DragLog($"hit test: {ex.Message}"); }
        return e.OriginalSource;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        var src = HitSource(e, sender);
        try { DragOverCore(sender, e, src); }
        catch (Exception ex) { DragLog($"pane {Index}: dragover error {ex.GetType().Name} {ex.Message}"); }
        DragLog($"pane {Index}: over {sender.GetType().Name} src={src?.GetType().Name} acc={e.AcceptedOperation} dest={DropDest(src)}");
    }

    void DragOverCore(object sender, DragEventArgs e, object? src)
    {
        var none = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        bool inside = e.DataView.Contains(DragFormat);
        if (!inside && !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        { HideDropZone(); SetDropHighlight(null); e.AcceptedOperation = none; e.Handled = true; return; }
        if (inside) SetDragVisual(e);
        bool copy = e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control);
        if (ReferenceEquals(sender, tree)) HideDropZone(); else ShowDropZone(copy);
        var dest = DropDest(src);
        if (dest == null) { SetDropHighlight(null); e.AcceptedOperation = none; e.Handled = true; return; }
        if (inside && (dragPaths.Any(p => Places.Same(p, dest)) || !copy && dragPaths.All(p => Places.Same(FileOps.ParentOf(p), dest))))
        {
            SetDropHighlight(null); e.AcceptedOperation = none; e.Handled = true; return;
        }
        // 폴더 칸·트리 줄 위면 그 칸을 강조 (빈 곳·파일 위 = 지금 폴더 → 아래 놓기 영역이 대신 보임)
        var box = DropContainer(src);
        SetDropHighlight(box != null && (box is TreeViewItem || CurrentFolder is not { } cf || !Places.Same(dest, cf)) ? box : null);
        e.AcceptedOperation = copy ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        var count = inside && dragPaths.Count > 1 ? $"{dragPaths.Count}개 → " : "";
        var destName = Path.GetFileName(dest.TrimEnd('\\'));
        if (destName.Length == 0) destName = dest;
        e.DragUIOverride.Caption = $"{count}{destName}(으)로 {(copy ? "복사" : "이동")}";
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        var dest = DropDest(HitSource(e, sender));
        HideDropZone();
        SetDropHighlight(null);
        e.Handled = true;
        if (dest == null || !e.DataView.Contains(DragFormat) && !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        { e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None; return; }
        Activated?.Invoke(this);
        bool move = !e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control);
        bool inside = e.DataView.Contains(DragFormat);
        // 이동도 이 앱이 직접 하므로 원래 앱에는 "복사"로 알림 → 원래 앱이 원본을 지우는 일이 없음
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        List<string> paths;
        var def = e.GetDeferral();
        try
        {
            if (inside) paths = dragPaths.ToList();
            else
            {
                var items = await e.DataView.GetStorageItemsAsync();
                paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
                if (paths.Count == 0 && items.Count > 0) { status.Text = "이 항목은 끌어서 가져올 수 없어요."; return; }
            }
        }
        catch (Exception ex) { Log.Crash("Drop", ex); status.Text = "놓은 항목을 읽을 수 없어요: " + ex.Message; return; }
        finally { def.Complete(); }
        Log.Trace($"pane {Index}: drop {(move ? "move" : "copy")} {paths.Count} → {dest} (inside={inside})");
        if (paths.Count > 0) await Transfer(paths, dest, move);
    }

    void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!IsDown(VirtualKey.Control)) return;
        var t = Cur; if (t == null) return;
        int d = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        SetView(t.View + (d > 0 ? 1 : -1));
        e.Handled = true;
    }

    /// <summary>네트워크 경로는 3초 안에 응답 없으면 중단</summary>
    static async Task<T> RunLimited<T>(Func<T> f, string path)
    {
        var task = Task.Run(f);
        if (Places.IsUnc(path)) return await task.WaitAsync(TimeSpan.FromSeconds(3));
        if (ShellNs.Is(path)) return await task.WaitAsync(TimeSpan.FromSeconds(20));
        return await task;
    }

    async void Load()
    {
        HideDropZone();
        Host?.PreviewPaneFor(this)?.HidePreview();
        Log.Trace($"pane {Index}: load {Cur?.Path} search='{Cur?.Search}'");
        if (tabs.SelectedItem is not TabViewItem ti || ti.Tag is not TabState t) return;
        searchCts?.Cancel();
        var path = t.Path;
        int gen = ++loadGen;
        ti.Header = Places.Display(path);
        crumbItems = ShellNs.Is(path) ? await ShellNs.Chain(path) : Places.Chain(path);
        if (gen != loadGen) return;
        ti.Header = Places.Display(path);
        BuildCrumbs();
        searchBox.PlaceholderText = $"{Places.Display(path)} 검색";
        ToolTipService.SetToolTip(addrHost, (path == Places.PC ? Places.PcName : path == Places.Home ? "홈" : path) + "\n빈 곳을 클릭하면 경로 입력 (Ctrl+L)");
        UpdateNav(t);
        UpdateSortUI(t);
        UpdateViewUI(t);
        newFolderBtn.IsEnabled = path != Places.Home && path != Places.PC && !ShellNs.Is(path);
        UpdatePinBtn();
        if (t.Search.Length > 0) { RunSearch(t, gen); return; }
        status.Text = Places.IsUnc(path) || ShellNs.Is(path) ? "연결하는 중…" : "불러오는 중…";
        List<FileItem> items; string? err = null;
        var sw = Stopwatch.StartNew();
        try { items = await RunLimited(() => Places.List(path), path); }
        catch (TimeoutException) { items = new(); err = "응답 없음 · 3초 안에 연결되지 않아 중단했어요"; }
        catch (UnauthorizedAccessException) { items = new(); err = "접근 권한이 없어요"; }
        catch (DirectoryNotFoundException) { items = new(); err = "폴더를 찾을 수 없어요"; }
        catch (Exception ex) { items = new(); err = ex.Message; }
        if (gen != loadGen) return;
        long listMs = sw.ElapsedMilliseconds;
        // 같은 폴더를 다시 읽을 때는 바뀌지 않은 항목의 썸네일을 그대로 씀 (새로 고침이 깜빡이거나 느려지지 않게)
        double? keepOffset = null;
        if (loadedPath != null && Places.Same(loadedPath, path))
        {
            // 새로 고침은 탐색기처럼 스크롤 위치를 그대로 (선택할 항목이 있으면 그쪽으로 가므로 제외)
            if (selectAfterLoad == null && FindScroller(ActiveView) is { } sc) keepOffset = sc.VerticalOffset;
            var old = new Dictionary<string, FileItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in loaded) if (o.Thumb != null) old[o.Path] = o;
            foreach (var n in items)
                if (old.TryGetValue(n.Path, out var o) && o.Modified == n.Modified && o.Size == n.Size)
                { n.Thumb = o.Thumb; n.ThumbPx = o.ThumbPx; }
        }
        loaded = items;
        loadedPath = path;
        lastError = err;
        ApplyView();
        if (keepOffset is > 0 && FindScroller(ActiveView) is { } sv2)
        {
            var off = keepOffset.Value;
            ActiveView.UpdateLayout();
            sv2.ChangeView(null, off, null, true);
        }
        Log.Trace($"pane {Index}: loaded {items.Count} in {listMs}ms, shown at {sw.ElapsedMilliseconds}ms");
    }
    string? loadedPath;
    bool bulkSelecting;

    void UpdateNav(TabState t)
    {
        backBtn.IsEnabled = t.Hi > 0;
        fwdBtn.IsEnabled = t.Hi < t.Hist.Count - 1;
        upBtn.IsEnabled = t.Search.Length > 0 || Places.Parent(t.Path) != null;
        flatBtn.IsChecked = t.Search == FlatQuery;
        flatBtn.IsEnabled = t.Search == FlatQuery || CanFlat(t);
        // 다른 폴더로 가면 폴더 구조 열기 버튼은 꺼짐 (트리는 펼친 그대로)
        if (structRoot != null && !Places.Same(structRoot, t.Path)) structRoot = null;
        structBtn.IsChecked = structRoot != null;
        structBtn.IsEnabled = structRoot != null || CanFlat(t);
        UpdateTreeFlat();
    }

    // ================= 하위 폴더 파일까지 보기 =================
    /// <summary>검색어 대신 쓰는 표시 (검색창에는 안 보임)</summary>
    const string FlatQuery = "\u0001flat";
    ToggleButton flatBtn = null!;
    static bool CanFlat(TabState t) => t.Path != Places.PC && t.Path != Places.Home && !ShellNs.Is(t.Path) && !t.Path.StartsWith("::");

    void ToggleFlat()
    {
        var t = Cur; if (t == null) return;
        if (t.Search == FlatQuery) { Log.Trace($"pane {Index}: flat off"); StartSearch(""); return; }
        if (!CanFlat(t)) { flatBtn.IsChecked = false; status.Text = "여기서는 하위 폴더 파일을 모아 볼 수 없어요. 폴더에 들어가세요."; return; }
        Log.Trace($"pane {Index}: flat on {t.Path}");
        searchBox.Text = "";
        foldersOnlyBtn.IsChecked = false;
        StartSearch(FlatQuery);
    }

    // ================= search =================
    void StartSearch(string q)
    {
        searchDebounce?.Stop();
        var t = Cur; if (t == null) return;
        q = (q ?? "").Trim();
        if (q == t.Search) return;
        t.Search = q;
        Load();
    }
    async void RunSearch(TabState t, int gen)
    {
        if (ShellNs.Is(t.Path)) { loaded = new(); lastError = "휴대폰 같은 기기 안에서는 검색이 안 돼요."; ApplyView(); return; }
        if (t.Path == Places.PC) { loaded = new(); lastError = "여기서는 검색이 안 돼요. 드라이브나 폴더에 들어가서 검색하세요."; ApplyView(); return; }
        searchCts?.Cancel();
        var cts = searchCts = new CancellationTokenSource();
        var q = t.Search; var root = t.Path;
        bool flat = q == FlatQuery;
        string label = flat ? "하위 폴더 파일" : $"'{q}'";
        lastError = null;
        status.Text = $"{label} 찾는 중…";
        var dq = DispatcherQueue;
        try
        {
            var res = await Task.Run(() => Places.Search(root, flat ? "*" : q, cts.Token,
                n => dq.TryEnqueue(() => { if (gen == loadGen) status.Text = $"{label} 찾는 중… {n}개"; }),
                filesOnly: flat, limit: flat ? Places.FlatLimit : Places.SearchLimit), cts.Token);
            if (gen != loadGen) return;
            if (flat) foreach (var r in res) r.InFlat = true;
            loaded = res;
            lastError = null;
            ApplyView();
            int lim = flat ? Places.FlatLimit : Places.SearchLimit;
            status.Text = (flat ? $"하위 폴더까지 파일 {res.Count:N0}개" : $"'{q}' 검색 결과 {res.Count}개 (하위 폴더 포함)")
                + (res.Count >= lim ? " · 너무 많아서 여기까지만 표시" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (gen == loadGen) { loaded = new(); lastError = "검색 실패: " + ex.Message; ApplyView(); } }
    }

    // ================= view =================
    void SetView(int v)
    {
        var t = Cur; if (t == null) return;
        v = Math.Clamp(v, 0, 10);
        Log.Trace($"pane {Index}: view {v}");
        if (t.View == v) { UpdateViewUI(t); return; }
        t.View = v;
        UpdateViewUI(t);
        ApplyView();
        StateChanged?.Invoke();
    }
    void UpdateViewUI(TabState t)
    {
        settingSlider = true; viewSlider.Value = t.View; settingSlider = false;
        viewLabel.Text = ViewShort[t.View];
        ToolTipService.SetToolTip(viewSlider, $"보기: {ViewNames[t.View]} · Ctrl+휠로도 바꿀 수 있어요");
        bool drives = IsDriveScreen(t);
        bool isList = !drives && t.View is 0 or 2;
        list.Visibility = isList ? Visibility.Visible : Visibility.Collapsed;
        grid.Visibility = isList ? Visibility.Collapsed : Visibility.Visible;
        head.Visibility = !drives && t.View == 0 ? Visibility.Visible : Visibility.Collapsed;
        var tpl = templates[drives ? DriveView : t.View];
        if (isList) { if (list.ItemTemplate != tpl) list.ItemTemplate = tpl; }
        else if (grid.ItemTemplate != tpl) grid.ItemTemplate = tpl;
    }

    async Task LoadThumb(FileItem fi, int px)
    {
        if (fi.ThumbLoading || fi.ThumbPx >= px || !fi.Realized) return;
        fi.ThumbLoading = true;
        try
        {
            var img = await Thumbs.Get(fi.Path, fi.IsFolder, px, XamlRoot?.RasterizationScale ?? 1, () => fi.Realized);
            if (img != null) { fi.Thumb = img; fi.ThumbPx = px; }
        }
        finally { fi.ThumbLoading = false; }
    }

    // ================= 우클릭 메뉴 (윈도 셸) =================
    void ShowShellMenu(bool onItems)
    {
        var t = Cur; if (t == null) return;
        var items = onItems ? ActiveView.SelectedItems.OfType<FileItem>().Select(f => f.Path).ToList() : new List<string>();
        string? folder = t.Path == Places.Home || t.Path == Places.PC ? null : t.Path;
        // 홈·내 PC의 빈 곳 메뉴는 셸 폴더로 만듦
        string? menuFolder = t.Path == Places.Home ? "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}"
                           : t.Path == Places.PC ? "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" : null;
        // 검색 결과처럼 폴더가 섞이면 첫 항목과 같은 폴더에 있는 것만 (셸 메뉴는 한 폴더 기준)
        if (items.Count > 1)
        {
            var p0 = Path.GetDirectoryName(items[0]);
            items = items.Where(x => string.Equals(Path.GetDirectoryName(x), p0, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        Log.Trace($"pane {Index}: shell menu items={items.Count} folder={folder}");
        var appItems = new List<ShellMenu.AppItem?> { ShellMenu.OpenInExplorerItem(ExplorerArgs(t.Path, items)) };
        bool fsFolder = t.Path != Places.Home && t.Path != Places.PC && !ShellNs.Is(t.Path);
        // 용량 그래프: 고른 폴더(드라이브 포함) 하나, 빈 곳이면 지금 폴더
        var spaceTarget = items.Count == 1 ? items[0] : items.Count == 0 && fsFolder ? t.Path : null;
        if (spaceTarget != null && !ShellNs.Is(spaceTarget) && Directory.Exists(spaceTarget))
            appItems.Add(new("용량 그래프", () => SpaceWindow.Open(spaceTarget, this)));
        if (items.Count == 0 && fsFolder)
        {
            appItems.Add(null);
            appItems.Add(new("폴더를 아래에 표시", () => { Settings.FoldersLast = !Settings.FoldersLast; App.Main?.Save(); Settings.RaiseView(); }, Settings.FoldersLast));
            appItems.Add(new("숨김 항목 표시", () => { Settings.ShowHidden = !Settings.ShowHidden; App.Main?.Save(); Settings.RaiseView(); }, Settings.ShowHidden));
        }
        // 파일·폴더 숨기기 / 숨김 해제 (드라이브·휴대폰 항목 제외)
        var hideable = items.Where(p => !ShellNs.Is(p) && Path.GetPathRoot(p) != p && (File.Exists(p) || Directory.Exists(p))).ToList();
        if (hideable.Count > 0)
        {
            bool allHidden = hideable.All(p => (File.GetAttributes(p) & System.IO.FileAttributes.Hidden) != 0);
            appItems.Add(new(allHidden ? "숨김 해제" : "숨기기", () => SetHidden(hideable, !allHidden)));
        }
        var hwnd = App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;
        var single = items.Count == 1 ? shown.FirstOrDefault(x => Places.Same(x.Path, items[0])) : null;
        string? verb;
        try
        {
            verb = ShellMenu.Show(hwnd, folder, items, v =>
            {
                // 폴더 열기는 윈도 탐색기 대신 이 칸에서
                if (single != null && single.IsFolder && v is "open" or "explore") { Navigate(single.Path); return true; }
                if (single != null && v == "rename") { Rename(single); return true; }
                return false;
            }, appItems, menuFolder);
        }
        catch (Exception ex) { Log.Crash("ShellMenu", ex); status.Text = "메뉴를 열 수 없어요: " + ex.Message; return; }
        if (verb == null || verb == ShellMenu.AppVerb || verb is "open" or "explore" or "rename" or "properties" or "copy" or "cut" or "copyaspath") return;
        // 압축 풀기, 삭제, 새로 만들기 같은 명령은 끝나면 목록 새로 고침
        ReloadSoon();
    }

    void SetHidden(List<string> paths, bool hide)
    {
        int fail = 0;
        foreach (var p in paths)
        {
            try
            {
                var a = File.GetAttributes(p);
                File.SetAttributes(p, hide ? a | System.IO.FileAttributes.Hidden : a & ~System.IO.FileAttributes.Hidden);
            }
            catch (Exception ex) { fail++; Log.Trace($"hide {p}: {ex.Message}"); }
        }
        Log.Trace($"pane {Index}: {(hide ? "hide" : "unhide")} {paths.Count} items, fail={fail}");
        if (fail > 0) status.Text = $"{fail}개 항목의 숨김 속성을 바꾸지 못했어요.";
        var dirs = paths.Select(Path.GetDirectoryName).Where(d => d != null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (Host != null) Host.RefreshFolders(dirs); else Load();
    }

    /// <summary>"윈도 탐색기에서 이 위치 열기"에 넘길 explorer.exe 인수</summary>
    static string ExplorerArgs(string cur, List<string> items)
    {
        static string Q(string p) => p.EndsWith('\\') ? p : "\"" + p + "\"";   // C:\ 처럼 \로 끝나면 따옴표 없이 (\"가 이스케이프로 읽힘)
        if (items.Count > 0)
        {
            var it = items[0];
            return ShellNs.Is(it) ? "\"shell:" + it + "\"" : "/select," + Q(it);
        }
        if (cur == Places.Home) return "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";
        if (cur == Places.PC) return "shell:MyComputerFolder";
        if (ShellNs.Is(cur)) return "\"shell:" + cur + "\"";
        return Q(cur);
    }

    // ================= 사각형 선택 (빈 곳에서 끌기) =================
    Canvas marqueeLayer = null!;
    Microsoft.UI.Xaml.Shapes.Rectangle marqueeRect = null!;
    ListViewBase? mqView;
    ScrollViewer? mqScroll;
    Windows.Foundation.Point mqStart;      // 내용 기준 좌표 (스크롤 포함)
    bool mqActive;
    HashSet<object> mqBase = new();

    /// <summary>윈도 강조색 (못 읽으면 기본 파랑), 투명도 alpha</summary>
    static Windows.UI.Color MarqueeColor(byte alpha)
    {
        var c = Windows.UI.Color.FromArgb(0xFF, 0x00, 0x78, 0xD4);
        try { if (Application.Current.Resources.TryGetValue("SystemAccentColor", out var o) && o is Windows.UI.Color ac) c = ac; } catch { }
        c.A = alpha;
        return c;
    }

    static ScrollViewer? FindScroll(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroll(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        return null;
    }

    static bool OverItemOrBar(DependencyObject? d, DependencyObject stop)
    {
        for (; d != null && d != stop; d = VisualTreeHelper.GetParent(d))
            if (d is SelectorItem or ScrollBar) return true;
        return false;
    }

    Windows.Foundation.Point MqContentPoint(Windows.Foundation.Point p) =>
        new(p.X + (mqScroll?.HorizontalOffset ?? 0), p.Y + (mqScroll?.VerticalOffset ?? 0));

    void OnMarqueePressed(object sender, PointerRoutedEventArgs e)
    {
        var v = (ListViewBase)sender;
        var pp = e.GetCurrentPoint(v);
        if (!pp.Properties.IsLeftButtonPressed || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
        if (OverItemOrBar(e.OriginalSource as DependencyObject, v)) return;
        mqView = v;
        mqScroll = FindScroll(v);
        mqStart = MqContentPoint(pp.Position);
        bool ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
        mqBase = ctrl ? v.SelectedItems.ToHashSet() : new HashSet<object>();
        if (!ctrl) v.SelectedItems.Clear();
        mqActive = false;
        v.CapturePointer(e.Pointer);
        v.Focus(FocusState.Pointer);
    }

    void OnMarqueeMoved(object sender, PointerRoutedEventArgs e)
    {
        var v = mqView;
        if (v == null || sender != v) return;
        var p = e.GetCurrentPoint(v).Position;
        // 가장자리에 가면 저절로 스크롤
        if (mqScroll != null)
        {
            double dy = p.Y < 12 ? -24 : p.Y > v.ActualHeight - 12 ? 24 : 0;
            double dx = p.X < 12 ? -24 : p.X > v.ActualWidth - 12 ? 24 : 0;
            if (dy != 0 || dx != 0) mqScroll.ChangeView(mqScroll.HorizontalOffset + dx, mqScroll.VerticalOffset + dy, null, true);
        }
        var cur = MqContentPoint(p);
        if (!mqActive && Math.Abs(cur.X - mqStart.X) < 4 && Math.Abs(cur.Y - mqStart.Y) < 4) return;
        mqActive = true;
        var r = new Windows.Foundation.Rect(mqStart, cur);   // 내용 좌표
        double ox = mqScroll?.HorizontalOffset ?? 0, oy = mqScroll?.VerticalOffset ?? 0;
        // 화면에 그릴 사각형 (목록 영역 안으로 잘라서)
        var vis = new Windows.Foundation.Rect(r.X - ox, r.Y - oy, r.Width, r.Height);
        vis.Intersect(new Windows.Foundation.Rect(0, 0, v.ActualWidth, v.ActualHeight));
        if (vis.IsEmpty) marqueeRect.Visibility = Visibility.Collapsed;
        else
        {
            var at = v.TransformToVisual(marqueeLayer).TransformPoint(new Windows.Foundation.Point(vis.X, vis.Y));
            Canvas.SetLeft(marqueeRect, at.X); Canvas.SetTop(marqueeRect, at.Y);
            marqueeRect.Width = vis.Width; marqueeRect.Height = vis.Height;
            marqueeRect.Visibility = Visibility.Visible;
        }
        bulkSelecting = true;
        try
        {
            for (int i = 0; i < v.Items.Count; i++)
            {
                // 화면 밖(가상화로 컨테이너가 없는) 항목은 그대로 둠
                if (v.ContainerFromIndex(i) is not FrameworkElement c || c.ActualWidth <= 0) continue;
                var b = c.TransformToVisual(v).TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
                b.X += ox; b.Y += oy;
                var hit = b; hit.Intersect(r);
                var item = v.Items[i];
                bool want = !hit.IsEmpty || mqBase.Contains(item);
                bool has = v.SelectedItems.Contains(item);
                if (want && !has) v.SelectedItems.Add(item);
                else if (!want && has) v.SelectedItems.Remove(item);
            }
        }
        finally { bulkSelecting = false; }
        UpdateStatus();
    }

    void OnMarqueeReleased(object sender, PointerRoutedEventArgs e)
    {
        if (mqView == null || sender != mqView) return;
        mqView.ReleasePointerCapture(e.Pointer);
        EndMarquee();
    }

    void EndMarquee()
    {
        if (mqView == null) return;
        bool was = mqActive;
        mqView = null; mqScroll = null; mqActive = false; mqBase.Clear();
        marqueeRect.Visibility = Visibility.Collapsed;
        if (was) { UpdateStatus(); UpdatePinBtn(); UpdateTargetUI(); UpdatePreview(); }
    }

    // ================= 옆 칸 미리보기 =================
    /// <summary>옆 칸에 미리보기를 띄운 항목 (마우스 거리로 흐리게 할 기준)</summary>
    FileItem? previewItem;
    /// <summary>선택 항목에서 이만큼(px) 안이면 또렷하게, PreviewFar까지 가면 다 사라짐. 칸 가장자리 PreviewEdge 안에서도 사라짐</summary>
    const double PreviewNear = 60, PreviewFar = 320, PreviewEdge = 48;

    /// <summary>그림·텍스트 파일 하나를 고르면 옆 칸(A↔B, C↔D)에 미리보기, 아니면 지움</summary>
    void UpdatePreview()
    {
        var target = Host?.PreviewPaneFor(this);
        if (target == null) return;
        var view = ActiveView;
        if (view.SelectedItems.Count == 1 && view.SelectedItem is FileItem { IsFolder: false } fi && !ShellNs.Is(fi.Path)
            && !fi.Path.StartsWith("::"))
        {
            previewItem = fi;
            target.ShowPreview(fi);
        }
        else { previewItem = null; target.HidePreview(); }
    }

    /// <summary>마우스가 선택 항목에서 멀어지거나 칸 경계에 다가가면 옆 칸 미리보기를 흐리게, 다시 오면 또렷하게</summary>
    void FadePreviewByPointer(Windows.Foundation.Point p)
    {
        if (previewItem == null || Host?.PreviewPaneFor(this) is not { } target) return;
        double edge = Math.Min(Math.Min(p.X, p.Y), Math.Min(ActualWidth - p.X, ActualHeight - p.Y));
        double op = Math.Clamp(edge / PreviewEdge, 0, 1);
        if (ActiveView.ContainerFromItem(previewItem) is FrameworkElement c && c.ActualWidth > 0)
        {
            var b = c.TransformToVisual(this).TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
            double dx = Math.Max(0, Math.Max(b.Left - p.X, p.X - b.Right)), dy = Math.Max(0, Math.Max(b.Top - p.Y, p.Y - b.Bottom));
            double d = Math.Sqrt(dx * dx + dy * dy);
            op = Math.Min(op, Math.Clamp(1 - (d - PreviewNear) / (PreviewFar - PreviewNear), 0, 1));
        }
        target.SetPreviewOpacity(op);
    }

    bool previewShown;
    public void SetPreviewOpacity(double op)
    {
        if (!previewShown) return;
        op = Math.Round(op, 2);
        if (previewLayer.Opacity != op) previewLayer.Opacity = op;
    }

    public async void ShowPreview(FileItem fi)
    {
        int gen = ++previewGen;
        double scale = XamlRoot?.RasterizationScale ?? 1;
        int w = (int)Math.Max(200, listArea.ActualWidth - 32), h = (int)Math.Max(200, listArea.ActualHeight - 80);
        PreviewResult r;
        try { r = await FilePreview.Load(fi.Path, fi.Size, w, h, scale); }
        catch (Exception ex) { Log.Trace($"preview fail {fi.Path}: {ex.Message}"); r = new(null, 0, 0, null, new() { "미리 보기 없음" }, true); }
        if (gen != previewGen) return;
        bool text = r.Text != null;
        var info = r.Info;
        if (text)
        {
            previewImg.Source = null;
            previewImg.Visibility = Visibility.Collapsed;
            previewTextBox.Text = r.Text!;
            previewTextBox.Visibility = Visibility.Visible;
        }
        else
        {
            previewTextBox.Visibility = Visibility.Collapsed;
            previewTextBox.Text = "";
            previewImg.Visibility = Visibility.Visible;
            previewImg.Source = r.Src;
            // 실제 픽셀보다 크게 늘리지 않음 (아이콘·작은 썸네일이 흐려지지 않게)
            previewImg.MaxWidth = r.PxW > 0 ? r.PxW / scale : double.PositiveInfinity;
            previewImg.MaxHeight = r.PxH > 0 ? r.PxH / scale : double.PositiveInfinity;
        }
        Log.Trace($"pane {Index}: preview {(text ? "text" : r.IsIcon ? "icon" : "image")} {fi.Path}");
        previewName.Text = fi.Name;
        if (fi.Size >= 0) info.Insert(info.Count > 0 && !text && !r.IsIcon ? 1 : 0, Places.Human(fi.Size));
        if (fi.Modified != default) info.Add(fi.DateText);
        previewInfo.Text = string.Join("  ·  ", info);
        previewShown = true;
        previewLayer.Visibility = Visibility.Visible;
        previewLayer.Opacity = 1;
    }

    public void HidePreview()
    {
        ++previewGen;   // 불러오는 중인 미리보기도 취소
        if (!previewShown) return;
        previewShown = false;
        previewLayer.Opacity = 0;
        if (previewHideTimer == null)
        {
            previewHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            previewHideTimer.Tick += (s, e) =>
            {
                previewHideTimer.Stop();
                if (previewShown) return;   // 그 사이 다시 띄움
                previewLayer.Visibility = Visibility.Collapsed;
                previewImg.Source = null;
                previewTextBox.Text = "";
            };
        }
        previewHideTimer.Start();
    }
    DispatcherTimer? previewHideTimer;

    void ReloadSoon()
    {
        var path = Cur?.Path;
        foreach (var ms in new[] { 700, 2500, 6000 })
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); if (Cur?.Path == path && Cur?.Search.Length == 0) Load(); };
            timer.Start();
        }
    }

    // ================= 이름 바꾸기 (F2, 제자리 편집) =================
    /// <summary>윈도 탐색기처럼 목록 안의 이름 자리에서 바로 편집. Enter·다른 곳 클릭 = 적용, Esc = 취소</summary>
    void Rename(FileItem fi)
    {
        if (fi.IsDrive || fi.IsDevice || ShellNs.Is(fi.Path)) { status.Text = "이 항목은 이름을 바꿀 수 없어요."; return; }
        var view = ActiveView;
        view.ScrollIntoView(fi);
        view.UpdateLayout();
        if (view.ContainerFromItem(fi) is not FrameworkElement c) return;
        Log.Trace($"pane {Index}: rename start {fi.Path}");
        BeginInlineEdit(c, fi.Name, fi.IsFolder, name => DoRename(fi, name), () => view.Focus(FocusState.Programmatic));
    }

    bool DoRename(FileItem fi, string name)
    {
        var dir = Path.GetDirectoryName(fi.Path);
        if (dir == null) return true;
        var target = Path.Combine(dir, name);
        try
        {
            if (fi.IsFolder) Directory.Move(fi.Path, target); else File.Move(fi.Path, target);
            Log.Trace($"pane {Index}: rename {fi.Path} -> {name}");
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dir };
            selectAfterLoad = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
            if (Host != null) Host.RefreshFolders(folders, dir, new[] { name }); else Load();
            if (Cur is { } t && t.Search.Length > 0) Load();   // 검색·하위 폴더 보기 목록도 다시
            if (fi.IsFolder) RenameTreePaths(fi.Path, target);
            return true;
        }
        catch (Exception ex) { status.Text = "이름을 바꿀 수 없어요: " + ex.Message; return false; }
    }

    /// <summary>폴더 트리에서 고른 폴더를 제자리에서 이름 바꾸기</summary>
    void BeginTreeRename(TreeViewNode n)
    {
        if (!CanDeleteNode(n)) { status.Text = "이 항목은 여기서 이름을 바꿀 수 없어요."; return; }
        if (tree.ContainerFromNode(n) is not FrameworkElement c) return;
        var ni = (NavItem)n.Content;
        Log.Trace($"pane {Index}: tree rename start {ni.Path}");
        BeginInlineEdit(c, ni.Name, true, name =>
        {
            var parent = FileOps.ParentOf(ni.Path);
            var target = Path.Combine(parent, name);
            try { Directory.Move(ni.Path, target); }
            catch (Exception ex) { status.Text = "이름을 바꿀 수 없어요: " + ex.Message; return false; }
            Log.Trace($"pane {Index}: tree rename {ni.Path} -> {name}");
            var old = ni.Path;
            RenameTreePaths(old, target);
            if (Host != null) Host.RefreshFolders(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent }, parent, new[] { name });
            return true;
        }, () => tree.Focus(FocusState.Programmatic));
    }

    /// <summary>폴더 이름이 바뀐 뒤: 트리 줄을 새 이름으로 바꾸고, 그 안을 보고 있던 탭은 새 경로로</summary>
    void RenameTreePaths(string oldPath, string newPath)
    {
        static string? Map(string p, string o, string n) =>
            Places.Same(p.TrimEnd('\\'), o.TrimEnd('\\')) ? n
            : p.StartsWith(o.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? n.TrimEnd('\\') + p.Substring(o.TrimEnd('\\').Length) : null;
        try
        {
            void Walk(IList<TreeViewNode> nodes)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n.Content is not NavItem ni || ni.IsSep) continue;
                    if (Places.Same(ni.Path.TrimEnd('\\'), oldPath.TrimEnd('\\')) && !tree.RootNodes.Contains(n))
                    {
                        // 줄을 새로 만들어 바꿈 (하위 줄 경로도 낡았으므로 다시 읽게)
                        var nn = new TreeViewNode { Content = new NavItem { Name = Path.GetFileName(newPath.TrimEnd('\\')), Path = newPath, Pinned = Pins.IsPinned(newPath) }, HasUnrealizedChildren = true };
                        bool sel = tree.SelectedNode == n;
                        nodes[i] = nn;
                        _ = LoadNavIcon((NavItem)nn.Content);
                        if (sel) tree.SelectedNode = nn;
                    }
                    else if (!n.HasUnrealizedChildren && n.Children.Count > 0) Walk(n.Children);
                }
            }
            Walk(tree.RootNodes);
        }
        catch (Exception ex) { Log.Crash("TreeRenamePaths", ex); }
        foreach (var o in tabs.TabItems.OfType<TabViewItem>())
        {
            if (o.Tag is not TabState ts) continue;
            for (int k = 0; k < ts.Hist.Count; k++) if (Map(ts.Hist[k], oldPath, newPath) is { } m) ts.Hist[k] = m;
            if (Map(ts.Path, oldPath, newPath) is { } np)
            {
                ts.Path = np;
                if (ts == Cur) Load();
                StateChanged?.Invoke();
            }
        }
    }

    /// <summary>
    /// anchor(목록 칸·트리 줄) 안에서 이름 글자를 찾아 그 자리에 편집 상자를 띄움. commit이 false를 돌려주면 계속 편집.
    /// 탐색기처럼 파일은 확장자 앞까지 선택.
    /// </summary>
    void BeginInlineEdit(FrameworkElement anchor, string name, bool isFolder, Func<string, bool> commit, Action refocus)
    {
        if (renamePopup != null) renamePopup.IsOpen = false;
        var tb = FindText(anchor, name);
        var target = (FrameworkElement?)tb ?? anchor;
        var b = target.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, target.ActualWidth, target.ActualHeight));
        var ab = anchor.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
        double fs = tb?.FontSize ?? 13;
        // 이름 글자 왼쪽에서 시작해 칸 오른쪽 끝까지 (너무 좁으면 최소 160)
        double left = b.Left - 6, width = Math.Max(160, ab.Right - left - 4);
        if (tb != null && tb.TextAlignment == TextAlignment.Center) { width = Math.Max(160, ab.Width); left = ab.Left + (ab.Width - width) / 2; }
        double height = Math.Max(26, fs + 14);
        var box = new TextBox
        {
            Text = name, FontSize = fs, Width = width, MinHeight = 0, Height = height,
            Padding = new Thickness(5, (height - fs * 1.33) / 2 - 1, 5, 0), MinWidth = 0, IsSpellCheckEnabled = false,
        };
        var popup = new Popup { XamlRoot = XamlRoot, Child = box, HorizontalOffset = left, VerticalOffset = b.Top + (b.Height - height) / 2 };
        renamePopup = popup;
        bool done = false;
        void Finish(bool apply)
        {
            if (done) return;
            var nm = box.Text.Trim();
            if (apply && nm.Length > 0 && nm != name)
            {
                if (nm.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    status.Text = "이름에는 \\ / : * ? \" < > | 를 쓸 수 없어요.";
                    box.Focus(FocusState.Programmatic);
                    return;
                }
                done = true;
                popup.IsOpen = false;
                if (!commit(nm)) { done = false; popup.IsOpen = true; box.Focus(FocusState.Programmatic); return; }
            }
            done = true;
            popup.IsOpen = false;
            if (renamePopup == popup) renamePopup = null;
            refocus();
        }
        box.KeyDown += (s, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; Finish(true); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; Finish(false); }
        };
        box.LostFocus += (s, e) => Finish(true);
        box.Loaded += (s, e) =>
        {
            box.Focus(FocusState.Programmatic);
            int dot = isFolder ? -1 : name.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : name.Length);
        };
        popup.IsOpen = true;
    }
    Popup? renamePopup;

    static TextBlock? FindText(DependencyObject root, string text)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var ch = VisualTreeHelper.GetChild(root, i);
            if (ch is TextBlock t && t.Text == text && t.Visibility == Visibility.Visible) return t;
            if (FindText(ch, text) is { } r) return r;
        }
        return null;
    }

    // ================= 우클릭 메뉴 (윈도 11 기본 메뉴) =================
    /// <summary>
    /// 탐색기 윈도 11 메뉴처럼 자주 쓰는 것만. 7-Zip·보내기 같은 나머지는 "추가 옵션 표시"(Shift+F10, Shift+우클릭)로 예전 셸 메뉴.
    /// at/pos가 없으면(메뉴 키) 선택 항목 옆에.
    /// </summary>
    void ShowAppMenu(bool onItems, FrameworkElement? at, Windows.Foundation.Point? pos)
    {
        var t = Cur; if (t == null) return;
        var view = ActiveView;
        var sel = onItems ? view.SelectedItems.OfType<FileItem>().ToList() : new List<FileItem>();
        if (onItems && sel.Count == 0) onItems = false;
        var single = sel.Count == 1 ? sel[0] : null;
        bool special = t.Path == Places.Home || t.Path == Places.PC;
        bool fsFolder = !special && !ShellNs.Is(t.Path) && !t.Path.StartsWith("::");
        bool realSel = sel.Count > 0 && sel.All(f => !f.IsDrive && !f.IsDevice && !ShellNs.Is(f.Path));
        Log.Trace($"pane {Index}: app menu items={sel.Count}");

        var menu = new MenuFlyout();
        MenuFlyoutItem Add(IList<MenuFlyoutItemBase> list, string text, string glyph, Action run, string? keys = null, bool enabled = true)
        {
            var it = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            if (glyph.Length > 0) it.Icon = new FontIcon { Glyph = glyph };
            if (keys != null) it.KeyboardAcceleratorTextOverride = keys;
            it.Click += (s, a) => { try { run(); } catch (Exception ex) { Log.Crash("AppMenu " + text, ex); } };
            list.Add(it);
            return it;
        }
        void Sep() { if (menu.Items.Count > 0 && menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator()); }
        var items = menu.Items;

        if (onItems)
        {
            if (single != null)
            {
                Add(items, "열기", "\uE8E5", () => Open(single), "Enter");
                if (single.IsFolder && !single.IsDevice) Add(items, "새 탭에서 열기", "\uE8A7", () => AddTab(single.Path, true, view: t.View));
                if (!single.IsFolder && !ShellNs.Is(single.Path))
                    Add(items, "연결 프로그램…", "\uE7AC", () => Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {single.Path}") { UseShellExecute = false }));
            }
            Sep();
            if (realSel)
            {
                Add(items, "잘라내기", "\uE8C6", () => ClipSet(true), "Ctrl+X");
                Add(items, "복사", "\uE8C8", () => ClipSet(false), "Ctrl+C");
            }
            if (single != null && single.IsFolder && realSel && FileClip.Get() is { Paths.Count: > 0 })
                Add(items, "붙여넣기", "\uE77F", () => _ = PasteInto(single.Path), "Ctrl+V");
            if (single != null && realSel) Add(items, "이름 바꾸기", "\uE8AC", () => Rename(single), "F2");
            if (realSel) Add(items, "삭제", "\uE74D", () => _ = DeleteSelected(false), "Delete");
            Sep();
            var folders = sel.Where(f => f.IsFolder && !f.IsDrive && !f.IsDevice && !ShellNs.Is(f.Path)).Select(f => f.Path).ToList();
            if (folders.Count == sel.Count && folders.Count > 0)
            {
                if (folders.All(Pins.IsPinned)) Add(items, "즐겨찾기에서 고정 해제", "\uE77A", () => _ = DoPin(folders, false));
                else Add(items, "즐겨찾기에 고정", "\uE718", () => _ = DoPin(folders, true));
            }
            if (sel.All(f => !ShellNs.Is(f.Path))) Add(items, "경로로 복사", "\uE62F", CopyAsPath, "Ctrl+Shift+C");
            if (single != null && single.IsFolder && !ShellNs.Is(single.Path) && Directory.Exists(single.Path))
                Add(items, "용량 그래프", "\uEB05", () => SpaceWindow.Open(single.Path, this));
            if (single != null && !ShellNs.Is(single.Path)) Add(items, "속성", "\uE946", ShowProperties, "Alt+Enter");
        }
        else
        {
            var sortSub = new MenuFlyoutSubItem { Text = "정렬 기준", Icon = new FontIcon { Glyph = "\uE8CB" } };
            var tmp = new MenuFlyout(); BuildSortMenu(tmp);
            foreach (var it in tmp.Items.ToList()) { tmp.Items.Remove(it); sortSub.Items.Add(it); }
            items.Add(sortSub);
            Add(items, "새로 고침", "\uE72C", () => Load(), "F5");
            Sep();
            if (fsFolder)
            {
                Add(items, "붙여넣기", "\uE77F", () => _ = Paste(), "Ctrl+V", FileClip.Get() is { Paths.Count: > 0 });
                var newSub = new MenuFlyoutSubItem { Text = "새로 만들기", Icon = new FontIcon { Glyph = "\uE710" } };
                Add(newSub.Items, "폴더", "\uE8F4", () => NewFolder(), "Ctrl+Shift+N");
                Add(newSub.Items, "텍스트 문서", "\uE8A5", () => NewTextFile());
                items.Add(newSub);
                Sep();
                items.Add(Toggle("숨김 항목 표시", Settings.ShowHidden, () => { Settings.ShowHidden = !Settings.ShowHidden; App.Main?.Save(); Settings.RaiseView(); }));
                items.Add(Toggle("폴더를 아래에 표시", Settings.FoldersLast, () => { Settings.FoldersLast = !Settings.FoldersLast; App.Main?.Save(); Settings.RaiseView(); }));
                items.Add(Toggle("하위 폴더 항목 표시", t.Search == FlatQuery, ToggleFlat, "Ctrl+B"));
                Sep();
                Add(items, "용량 그래프", "\uEB05", () => SpaceWindow.Open(t.Path, this));
                Add(items, "경로로 복사", "\uE62F", () => SetClipText(Quote(t.Path)));
            }
            Add(items, "윈도 탐색기에서 열기", "\uEC50", () => ShellMenu.OpenInExplorer(ExplorerArgs(t.Path, new List<string>())));
            if (fsFolder) Add(items, "속성", "\uE946", () => OpenProperties(t.Path), "Alt+Enter");
        }
        Sep();
        Add(items, "추가 옵션 표시", "\uE712", () => DispatcherQueue.TryEnqueue(() => ShowShellMenu(onItems)), "Shift+F10");

        if (at != null && pos != null) menu.ShowAt(at, pos.Value);
        else
        {
            FrameworkElement anchor = single != null && view.ContainerFromItem(single) is FrameworkElement c ? c : view;
            menu.ShowAt(anchor, new Windows.Foundation.Point(Math.Min(40, anchor.ActualWidth / 2), Math.Min(anchor.ActualHeight / 2, 40)));
        }
    }

    static ToggleMenuFlyoutItem Toggle(string text, bool on, Action run, string? keys = null)
    {
        var it = new ToggleMenuFlyoutItem { Text = text, IsChecked = on };
        if (keys != null) it.KeyboardAcceleratorTextOverride = keys;
        it.Click += (s, e) => run();
        return it;
    }

    static string Quote(string p) => "\"" + p + "\"";

    static void SetClipText(string text)
    {
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
    }

    /// <summary>탐색기 "경로로 복사"처럼 "C:\..." 따옴표 붙여서 한 줄에 하나</summary>
    void CopyAsPath()
    {
        var paths = ActiveView.SelectedItems.OfType<FileItem>().Where(f => !ShellNs.Is(f.Path)).Select(f => f.Path).ToList();
        if (paths.Count == 0 && Cur is { } t && CanFlat(t)) paths.Add(t.Path);
        if (paths.Count == 0) return;
        try { SetClipText(string.Join("\r\n", paths.Select(Quote))); status.Text = paths.Count == 1 ? "경로를 복사했어요." : $"경로 {paths.Count}개를 복사했어요."; }
        catch (Exception ex) { status.Text = "클립보드를 쓸 수 없어요: " + ex.Message; }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool SHObjectProperties(IntPtr hwnd, uint type, string name, string? page);

    /// <summary>윈도 속성 창 (선택 항목 하나, 없으면 지금 폴더). 여러 개는 추가 옵션 메뉴에서</summary>
    void ShowProperties()
    {
        var sel = ActiveView.SelectedItems.OfType<FileItem>().ToList();
        if (sel.Count > 1) { ShowShellMenu(true); return; }
        var p = sel.Count == 1 ? sel[0].Path : Cur is { } t && CanFlat(t) ? t.Path : null;
        if (p != null && !ShellNs.Is(p)) OpenProperties(p);
    }

    void OpenProperties(string path)
    {
        Log.Trace($"pane {Index}: properties {path}");
        var hwnd = App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;
        try { if (!SHObjectProperties(hwnd, 0x2 /* SHOP_FILEPATH */, path, null)) status.Text = "속성 창을 열 수 없어요."; }
        catch (Exception ex) { Log.Crash("Properties", ex); }
    }

    /// <summary>폴더 위에서 붙여넣기 → 그 폴더 안으로</summary>
    async Task PasteInto(string dest)
    {
        var c = FileClip.Get();
        if (c == null || c.Value.Paths.Count == 0) { status.Text = "클립보드에 파일이 없어요."; return; }
        var (paths, move) = c.Value;
        var r = await Transfer(paths, dest, move);
        if (move && r == FileOps.Result.Done) FileClip.ClearAfterMove();
    }

    /// <summary>새 텍스트 문서를 만들고 바로 이름 편집 (탐색기와 같음)</summary>
    void NewTextFile()
    {
        var t = Cur; if (t == null || !CanFlat(t)) return;
        var name = "새 텍스트 문서.txt";
        for (int k = 2; File.Exists(Path.Combine(t.Path, name)) || Directory.Exists(Path.Combine(t.Path, name)); k++) name = $"새 텍스트 문서 ({k}).txt";
        try { File.WriteAllBytes(Path.Combine(t.Path, name), Array.Empty<byte>()); }
        catch (Exception ex) { status.Text = "파일을 만들 수 없어요: " + ex.Message; return; }
        Log.Trace($"pane {Index}: new text file {name}");
        if (t.Search.Length > 0) { t.Search = ""; searchBox.Text = ""; }
        selectAfterLoad = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        renameAfterLoad = name;
        Load();
    }
    /// <summary>다음 Load 뒤 이 이름을 제자리 편집 (새 텍스트 문서)</summary>
    string? renameAfterLoad;

    // ================= new folder =================
    /// <summary>dir/node가 없으면 지금 폴더에, 있으면 트리에서 고른 폴더에 만듦</summary>
    async void NewFolder(string? dir = null, TreeViewNode? node = null)
    {
        Log.Trace($"pane {Index}: new folder {(dir ?? "(current)")}");
        var t = Cur;
        dir ??= t?.Path;
        if (dir == null) return;
        if (dir == Places.Home || dir == Places.PC) { status.Text = "여기에는 폴더를 만들 수 없어요. 드라이브나 폴더에 들어가세요."; return; }
        var box = new TextBox { Text = Places.UniqueName(dir, "새 폴더"), MinWidth = 320 };
        box.Loaded += (s, e) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        var dlg = new ContentDialog
        {
            Title = "새 폴더",
            Content = box,
            PrimaryButtonText = "만들기",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
        };
        bool done = false;
        box.KeyDown += (s, e) => { if (e.Key == VirtualKey.Enter && !done) { done = true; dlg.Hide(); CreateFolder(dir, box.Text, node); e.Handled = true; } };
        var r = await dlg.ShowAsync();
        if (r == ContentDialogResult.Primary && !done) { done = true; CreateFolder(dir, box.Text, node); }
    }
    void CreateFolder(string dir, string raw, TreeViewNode? node)
    {
        var name = (raw ?? "").Trim();
        if (name.Length == 0) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { status.Text = "폴더 이름에는 \\ / : * ? \" < > | 를 쓸 수 없어요."; return; }
        var full = Path.Combine(dir, name);
        if (Directory.Exists(full) || File.Exists(full)) { status.Text = $"'{name}'이(가) 이미 있어요."; return; }
        try { Directory.CreateDirectory(full); }
        catch (Exception ex) { status.Text = "폴더를 만들 수 없어요: " + ex.Message; return; }
        Log.Trace($"pane {Index}: created {full}");
        if (node != null) AddTreeChild(node, name, full);
        var t = Cur;
        bool here = t != null && Places.Same(t.Path.TrimEnd('\\'), dir.TrimEnd('\\'));
        if (here && t!.Search.Length > 0) { t.Search = ""; searchBox.Text = ""; }
        // 이 칸·다른 칸에서 같은 폴더를 보고 있으면 새로 읽고 새 폴더 선택
        if (Host != null) Host.RefreshFolders(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dir }, dir, new[] { name });
        else if (here) { selectAfterLoad = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name }; Load(); }
        status.Text = $"'{name}' 폴더를 만들었어요.";
    }

    /// <summary>트리에서 만든 새 폴더를 부모 줄 아래에 이름 순서대로 넣고 펼침</summary>
    void AddTreeChild(TreeViewNode parent, string name, string full)
    {
        try
        {
            if (!parent.HasUnrealizedChildren)
            {
                if (parent.Children.Any(c => c.Content is NavItem k && Places.Same(k.Path, full))) { parent.IsExpanded = true; return; }
                var ni = new NavItem { Name = name, Path = full, Pinned = Pins.IsPinned(full) };
                int at = 0;
                while (at < parent.Children.Count && parent.Children[at].Content is NavItem k && Places.NaturalCompare(k.Name, name) < 0) at++;
                parent.Children.Insert(at, new TreeViewNode { Content = ni, HasUnrealizedChildren = true });
                _ = LoadNavIcon(ni);
            }
            // 아직 안 읽은 줄은 펼칠 때 OnTreeExpanding이 새 폴더까지 읽음
            parent.IsExpanded = true;
        }
        catch (Exception ex) { Log.Crash("TreeNewFolder", ex); }
    }

    // ================= sort / filter =================
    void SetSort(string key)
    {
        Log.Trace($"pane {Index}: sort {key}");
        var t = Cur; if (t == null) return;
        if (t.SortKey == key) t.Desc = !t.Desc;
        else { t.SortKey = key; t.Desc = key is "date" or "size"; }
        UpdateSortUI(t);
        ApplyView();
        StateChanged?.Invoke();
    }
    void UpdateSortUI(TabState t)
    {
        foreach (var (key, label) in Sorts)
        {
            bool on = t.SortKey == key;
            string arrow = on ? (t.Desc ? " ↓" : " ↑") : "";
            sortBtns[key].IsChecked = on;
            sortBtns[key].Content = label + arrow;
            headBtns[key].Content = (key switch { "name" => "이름", "date" => "수정한 날짜", "type" => (t.Search.Length > 0 ? "위치" : "유형"), _ => "크기" }) + arrow;
            if (key == "type") { bool fl = t.Search == FlatQuery; headBtns[key].Background = fl ? Theme.FlatBrush : Theme.Transparent; headBtns[key].Padding = fl ? new Thickness(6, 0, 6, 0) : new Thickness(0); headBtns[key].Margin = fl ? new Thickness(-6, 3, 0, 3) : new Thickness(0); }
        }
    }

    void ApplyView()
    {
        var t = Cur; if (t == null) return;
        var arr = foldersOnlyBtn.IsChecked == true ? loaded.Where(i => i.IsFolder || i.IsDrive).ToList() : loaded.ToList();
        if (t.Path != Places.Home && t.Path != Places.PC || t.Search.Length > 0)
        {
            int dir = t.Desc ? -1 : 1;
            arr.Sort((a, b) =>
            {
                if (a.IsFolder != b.IsFolder) return a.IsFolder != Settings.FoldersLast ? -1 : 1;
                int v = t.SortKey switch
                {
                    "date" => a.Modified.CompareTo(b.Modified),
                    "type" => string.Compare(a.TypeOrLocation, b.TypeOrLocation, StringComparison.CurrentCultureIgnoreCase),
                    "size" => a.Size.CompareTo(b.Size),
                    _ => 0,
                };
                if (v == 0) v = Places.NaturalCompare(a.Name, b.Name);
                return v * dir;
            });
        }
        FileClip.CheckStale();
        foreach (var f in arr) f.IsCut = FileClip.IsCut(f.Path);
        shown = arr;
        Log.Trace($"pane {Index}: show {arr.Count} items view={t.View}");
        UpdateViewUI(t);
        var view = ActiveView;
        (view == list ? (ListViewBase)grid : list).ItemsSource = null;
        view.ItemsSource = shown;
        if (selectAfterLoad != null)
        {
            var names = selectAfterLoad;
            selectAfterLoad = null;
            var hits = shown.Where(x => names.Contains(x.Name)).ToList();
            if (hits.Count > 0)
            {
                // 하나씩 넣을 때마다 상태 표시줄을 다시 계산하면 개수의 제곱만큼 느려짐 → 다 넣고 한 번만
                bulkSelecting = true;
                try
                {
                    view.SelectedItems.Clear();
                    if (hits.Count == shown.Count) view.SelectAll();
                    else foreach (var h in hits) view.SelectedItems.Add(h);
                }
                finally { bulkSelecting = false; }
                UpdatePinBtn(); UpdateTargetUI();
                view.ScrollIntoView(hits[0]);
                view.Focus(FocusState.Programmatic);
                if (renameAfterLoad != null && hits.Count == 1 && hits[0].Name == renameAfterLoad)
                {
                    var h0 = hits[0];
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Rename(h0));
                }
            }
        }
        renameAfterLoad = null;
        UpdateStatus();
    }

    void UpdateStatus()
    {
        if (lastError != null) { status.Text = lastError; return; }
        var t = Cur;
        var view = ActiveView;
        int sel = view.SelectedItems.Count;
        var s = t != null && t.Search == FlatQuery ? $"하위 폴더까지 파일 {shown.Count:N0}개"
            : t != null && t.Search.Length > 0 ? $"'{t.Search}' 검색 결과 {shown.Count}개 (하위 폴더 포함)" : $"{shown.Count}개 항목";
        if (sel > 0)
        {
            long sum = 0;
            foreach (var o in view.SelectedItems) if (o is FileItem { IsFolder: false, Size: > 0 } fi) sum += fi.Size;
            s += $"     {sel}개 항목 선택함" + (sum > 0 ? $" · {Places.Human(sum)}" : "");
            if (sel == 1 && view.SelectedItem is FileItem { HasCapacity: true } d) s += $" · {d.CapacityText} · {d.UsedText}";
        }
        else if (t != null && IsDriveScreen(t))
        {
            var ds = shown.Where(x => x.HasCapacity).ToList();
            if (ds.Count > 0) s += $"     전체 {Places.Human(ds.Sum(x => x.DriveTotal))} 중 {Places.Human(ds.Sum(x => x.DriveFree))} 사용 가능";
        }
        status.Text = s;
    }
}
