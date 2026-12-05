using System.Globalization;
using System.Runtime.InteropServices;
using Companion;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Win32;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace OpenCalendarCompanion;

public sealed partial class CalendarWindow : Window
{
    const string SettingsKey = @"Software\OpenCalendarCompanion", OpenerSetting = "AppointmentOpener";
    static readonly string[] Presets =
    [
        "C50F1F", "A74109", "FF8C00", "EAA300", "13A10E", "00B7C3", "73AA24", "00BCF2", "7160E8", "E43BA6",
        "859599", "005B70", "7A7574", "5D5A58", "393939", "750B1C", "DA3B01", "4D291C", "C19C00", "0B6A0B",
        "006666", "498205", "003966", "401B6C", "77004D"
    ];
    readonly ICalendarSource source;
    readonly DispatcherQueueTimer refreshTimer, minuteTimer, searchTimer;
    readonly AccessibilitySettings accessibility = new();
    readonly string settingsKey;
    IReadOnlyList<CalendarItem> events = [];
    IReadOnlyDictionary<string, string> categories = new Dictionary<string, string>();
    DateTime selected = DateTime.Today, loadedAt, lastShown;
    DateTime rangeStart, rangeEnd;
    string query = "", opener = EventOpener.Web;
    bool ready, loading, showAllDay = true, weekStartsMonday, showWeekNumbers;
    IReadOnlyList<CalendarItem> visible = [];
    int loadVersion;
    CancellationTokenSource? loadCancellation;
    Canvas? timeline;
    Rectangle? nowLine;
    CalendarItem? nextEvent;

    public CalendarWindow(AppInfo app, ICalendarSource source)
    {
        this.source = source;
        settingsKey = app.IsDemo ? SettingsKey + @"\Demo" : SettingsKey;
        InitializeComponent();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        presenter = (OverlappedPresenter)AppWindow.Presenter;
        windowProc = WindowMessage;
        refreshTimer = DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromMinutes(5);
        refreshTimer.Tick += (_, _) => RequestRefresh();
        minuteTimer = DispatcherQueue.CreateTimer();
        minuteTimer.Interval = TimeSpan.FromMinutes(1);
        minuteTimer.Tick += (_, _) => UpdateClock();
        searchTimer = DispatcherQueue.CreateTimer();
        searchTimer.Interval = TimeSpan.FromMilliseconds(200);
        searchTimer.IsRepeating = false;
        searchTimer.Tick += async (_, _) =>
        {
            query = SearchBox.Text.Trim();
            await LoadAsync();
        };
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(settingsKey);
            if (settings?.GetValue(OpenerSetting) is string saved && EventOpener.IsValid(saved))
                opener = saved;
            ViewPicker.SelectedIndex = settings?.GetValue("View") as string == "agenda" ? 1 : 0;
            showAllDay = settings?.GetValue("ShowAllDay") is not 0;
            weekStartsMonday = settings?.GetValue("WeekStartsMonday") is 1;
            showWeekNumbers = weekStartsMonday && settings?.GetValue("ShowWeekNumbers") is 1;
            keepOpen = settings?.GetValue("KeepOpen") is 1 || Environment.GetEnvironmentVariable("OCC_PIN") == "1";
        }
        catch (System.Security.SecurityException ex) { ShowStatus("Could not read preferences: " + ex.Message, false); }
        DatePicker.FirstDayOfWeek = FirstDayOfWeek;
        DatePicker.Date = new DateTimeOffset(selected);
        ready = true;
        Root.ActualThemeChanged += (_, _) => Render(false);
        InitializePopup(app);
        Render(true);
        refreshTimer.Start();
        minuteTimer.Start();
    }

    async Task OnShownAsync()
    {
        if (DateTime.UtcNow - lastShown > TimeSpan.FromMinutes(10) && lastShown != default)
            SelectDate(DateTime.Today);
        lastShown = DateTime.UtcNow;
        await LoadAsync(DateTime.UtcNow - loadedAt > TimeSpan.FromMinutes(1));
        if (!disposed) UpdateClock();
    }

    async Task LoadAsync(bool force = false)
    {
        if (disposed) return;
        var start = query.Length > 0 ? DateTime.Today.AddDays(-30) :
            CalendarLayout.WeekStart(selected, weekStartsMonday).AddDays(-7);
        var end = query.Length > 0 ? DateTime.Today.AddDays(90) : start.AddDays(42);
        if (!force && rangeStart <= start && rangeEnd >= end)
        {
            Render(true);
            return;
        }
        loadCancellation?.Cancel();
        loadCancellation?.Dispose();
        var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        loadCancellation = cancellation;
        var version = ++loadVersion;
        var firstLoad = loadedAt == default;
        loading = true;
        LoadingBar.IsIndeterminate = true;
        LoadingBar.Visibility = Visibility.Visible;
        var slow = DispatcherQueue.CreateTimer();
        slow.Interval = TimeSpan.FromMilliseconds(1500);
        slow.IsRepeating = false;
        slow.Tick += (_, _) =>
        {
            if (version == loadVersion && !disposed && events.Count == 0)
                EmptyMessage.Text = "Still loading your calendar...";
        };
        slow.Start();
        try
        {
            var data = await source.GetAsync(start, end, cancellation.Token);
            if (disposed || version != loadVersion) return;
            events = data.Events.Select(CalendarItem.From).ToList();
            categories = data.Categories;
            rangeStart = start;
            rangeEnd = end;
            loadedAt = DateTime.UtcNow;
            StatusBar.IsOpen = false;
            Render(firstLoad || !force);
        }
        catch (Exception ex)
        {
            if (disposed || version != loadVersion) return;
            var message = ex is OperationCanceledException && cancellation.IsCancellationRequested
                ? "The request timed out. Please try again." : ex.Message;
            ShowStatus("Couldn't load your calendar. " + message, true);
            EmptyMessage.Text = events.Count == 0 ? "Your calendar couldn't be loaded." : "";
        }
        finally
        {
            slow.Stop();
            if (!disposed && version == loadVersion)
            {
                loading = false;
                LoadingBar.IsIndeterminate = false;
                LoadingBar.Visibility = Visibility.Collapsed;
            }
            if (ReferenceEquals(loadCancellation, cancellation)) loadCancellation = null;
            cancellation.Dispose();
        }
    }

    void ShowStatus(string message, bool retry)
    {
        StatusBar.Message = message;
        StatusBar.Severity = retry ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        StatusBar.ActionButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        StatusBar.IsOpen = true;
    }

    void SelectDate(DateTime date)
    {
        selected = date.Date;
        DatePicker.Date = new DateTimeOffset(selected);
        if (!ready) return;
        Render(true);
        _ = LoadAsync();
    }

    void Render(bool scroll)
    {
        if (!ready || disposed) return;
        visible = events.Where(item => item.IsVisible(showAllDay)).ToList();
        RenderWeek();
        var offset = CalendarScroller.VerticalOffset;
        var focused = Root.XamlRoot is { } root ? (FocusManager.GetFocusedElement(root) as FrameworkElement)?.Tag as string : null;
        timeline = null;
        nowLine = null;
        EventsPanel.Children.Clear();
        var found = query.Length > 0 ? visible.Where(item => item.Matches(query)).OrderBy(item => item.Start).ToList() : null;
        if (found != null)
            RenderAgenda(found.GroupBy(item => item.Start.Date).Select(group => (group.Key, group.AsEnumerable())));
        else if (ViewPicker.SelectedIndex == 1)
            RenderAgenda(Enumerable.Range(0, 14).Select(day =>
            {
                var date = selected.AddDays(day);
                return (date, visible.Where(item => item.OccursOn(date)).OrderByDescending(item => item.IsAllDay).ThenBy(item => item.Start).AsEnumerable());
            }));
        else RenderDay();
        EmptyMessage.Visibility = query.Length > 0 && found?.Count == 0 || ViewPicker.SelectedIndex == 1 && EventsPanel.Children.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Text = query.Length > 0 ? $"No events match \"{query}\"" : "Nothing scheduled yet";
        if (events.Count == 0 && loadedAt == default)
        {
            EmptyMessage.Visibility = Visibility.Visible;
            EmptyMessage.Text = loading ? "Loading your calendar..." : "Your calendar will appear here";
        }
        UpdateClock();
        if (focused != null) FindEventButton(EventsPanel, focused)?.Focus(FocusState.Programmatic);
        if (scroll && timeline != null)
        {
            var items = CalendarLayout.Arrange(visible, selected);
            var first = items.FirstOrDefault()?.StartMinute / 60 ?? 8;
            var target = Math.Min(first, 8);
            if (selected == DateTime.Today)
            {
                var now = DateTime.Now.TimeOfDay.TotalHours - 1;
                var last = items.Count > 0 ? items.Max(item => item.StartMinute) / 60 - .5 : now;
                target = Math.Min(now, Math.Max(last, first - .25));
            }
            offset = Math.Max(0, target) * CalendarLayout.HourHeight;
        }
        else if (scroll) offset = 0;
        void SetScroll(object? sender, object args)
        {
            EventsPanel.LayoutUpdated -= SetScroll;
            if (!disposed) CalendarScroller.ChangeView(null, offset, null, true);
        }
        EventsPanel.LayoutUpdated += SetScroll;
    }

    static Button? FindEventButton(DependencyObject parent, string id)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button { Tag: string tag } button && tag == id) return button;
            if (FindEventButton(child, id) is { } found) return found;
        }
        return null;
    }

    Windows.Globalization.DayOfWeek FirstDayOfWeek =>
        weekStartsMonday ? Windows.Globalization.DayOfWeek.Monday : Windows.Globalization.DayOfWeek.Sunday;

    void RenderWeek()
    {
        WeekStrip.Children.Clear();
        WeekNumberText.Visibility = showWeekNumbers ? Visibility.Visible : Visibility.Collapsed;
        if (showWeekNumbers)
        {
            var (year, number) = CalendarLayout.IsoWeek(selected);
            WeekNumberText.Text = $"Week {number}";
            ToolTipService.SetToolTip(WeekNumberText, $"ISO week {number}, {year}");
            AutomationProperties.SetName(WeekNumberText, $"ISO week {number}, {year}");
        }
        var start = CalendarLayout.WeekStart(selected, weekStartsMonday);
        for (var index = 0; index < 7; index++)
        {
            var date = start.AddDays(index);
            var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new TextBlock { Text = date.ToString("ddd")[..1], FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock
            {
                Text = date.Day.ToString(), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = date == DateTime.Today ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal
            });
            content.Children.Add(new Ellipse
            {
                Width = 4, Height = 4, Fill = new SolidColorBrush(Colors.Gray),
                Opacity = visible.Any(item => item.OccursOn(date) && !item.Event.IsCancelled) ? 1 : 0
            });
            var button = new ToggleButton
            {
                Content = content, IsChecked = date == selected, Padding = new Thickness(3, 5, 3, 5),
                HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0
            };
            AutomationProperties.SetName(button, date.ToString("D") + (date == DateTime.Today ? ", today" : ""));
            button.Click += (_, _) => SelectDate(date);
            Grid.SetColumn(button, index);
            WeekStrip.Children.Add(button);
        }
    }

    void RenderDay()
    {
        foreach (var item in visible.Where(item => item.IsAllDay && item.OccursOn(selected)))
            EventsPanel.Children.Add(EventCard(item, false));
        timeline = new Canvas { Height = CalendarLayout.HourHeight * 24, HorizontalAlignment = HorizontalAlignment.Stretch };
        var canvas = timeline;
        var placements = CalendarLayout.Arrange(visible, selected);
        var cards = new List<(EventPlacement Placement, FrameworkElement Card)>();
        var lines = new List<Rectangle>();
        for (var hour = 0; hour < 24; hour++)
        {
            var label = new TextBlock { Text = selected.AddHours(hour).ToString("t"), FontSize = 11, Opacity = .7, Width = 55 };
            Canvas.SetTop(label, hour * CalendarLayout.HourHeight + 4);
            canvas.Children.Add(label);
            foreach (var half in new[] { 0, .5 })
            {
                var line = new Rectangle { Height = 1, Fill = new SolidColorBrush(Colors.Gray), Opacity = half == 0 ? .3 : .12 };
                Canvas.SetLeft(line, 58);
                Canvas.SetTop(line, (hour + half) * CalendarLayout.HourHeight);
                lines.Add(line);
                canvas.Children.Add(line);
            }
        }
        foreach (var placement in placements)
        {
            var card = EventCard(placement.Item, true, (placement.EndMinute - placement.StartMinute) / 60 * CalendarLayout.HourHeight - 2);
            Canvas.SetTop(card, placement.StartMinute / 60 * CalendarLayout.HourHeight);
            cards.Add((placement, card));
            canvas.Children.Add(card);
        }
        nowLine = new Rectangle { Height = 2, Fill = new SolidColorBrush(Colors.IndianRed), IsHitTestVisible = false };
        Canvas.SetLeft(nowLine, 54);
        canvas.Children.Add(nowLine);
        void Resize()
        {
            var width = Math.Max(1, canvas.ActualWidth - 60);
            foreach (var (placement, card) in cards)
            {
                Canvas.SetLeft(card, 60 + width * placement.Column / placement.Columns);
                card.Width = Math.Max(1, width * placement.Span / placement.Columns - 3);
            }
            foreach (var line in lines) line.Width = width;
            if (nowLine != null) nowLine.Width = width + 4;
        }
        canvas.SizeChanged += (_, _) => Resize();
        EventsPanel.Children.Add(canvas);
    }

    void RenderAgenda(IEnumerable<(DateTime Day, IEnumerable<CalendarItem> Items)> groups)
    {
        foreach (var (day, items) in groups)
        {
            var list = items.ToList();
            if (list.Count == 0) continue;
            EventsPanel.Children.Add(new TextBlock
            {
                Text = (day == DateTime.Today ? "Today - " : "") + day.ToString("D"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4)
            });
            foreach (var item in list) EventsPanel.Children.Add(EventCard(item, false));
        }
    }

    FrameworkElement EventCard(CalendarItem item, bool timed, double height = 0)
    {
        var data = item.Event;
        var compact = timed && height < 55;
        var details = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Top };
        var title = new TextBlock
        {
            Text = data.Subject, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap, MaxLines = timed ? 2 : 3
        };
        if (data.IsCancelled || data.Response == "Declined")
            title.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        details.Children.Add(title);
        if (!compact)
        {
            details.Children.Add(new TextBlock
            {
                Text = item.IsAllDay ? "All day" : $"{item.Start:t} - {item.End:t}",
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!timed || height >= 90)
            {
                var extra = new[] { data.Location, data.IsOrganizer ? null : data.Organizer }.Where(value => !string.IsNullOrWhiteSpace(value));
                details.Children.Add(new TextBlock { Text = string.Join(" - ", extra), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            }
            var status = data.IsCancelled ? "Cancelled" : data.Response == "Declined" ? "Declined" :
                IsTentative(item) ? "Tentative" : data.ShowAs == "Free" ? "Free" : null;
            if (status != null || data.IsRecurring)
                details.Children.Add(new TextBlock { Text = string.Join(" - ", new[] { status, data.IsRecurring ? "Recurring" : null }.Where(value => value != null)), FontSize = 11 });
        }
        var button = new Button
        {
            Content = details, Tag = data.Id, Padding = new Thickness(12, compact ? 1 : 6, data.JoinUrl != null ? 42 : 8, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            MinWidth = 0, MinHeight = timed ? 0 : 70, CornerRadius = new CornerRadius(6),
            ContextFlyout = EventMenu(item)
        };
        AutomationProperties.SetName(button, $"{data.Subject}, {(item.IsAllDay ? "all day" : $"{item.Start:t} to {item.End:t}")}" +
            (IsTentative(item) ? ", tentative" : "") + (data.IsCancelled ? ", cancelled" : "") + (data.Response == "Declined" ? ", declined" : ""));
        ToolTipService.SetToolTip(button, string.Join(Environment.NewLine,
            new[] { data.Subject, $"{item.Start:g} - {item.End:g}", data.Location, data.Organizer }.Where(value => !string.IsNullOrEmpty(value))));
        button.Click += (_, _) => OpenEvent(item);
        var accent = CategoryColor(item);
        if (!accessibility.HighContrast)
        {
            button.Background = new SolidColorBrush(Color.FromArgb(32, accent.R, accent.G, accent.B));
            if (data.ShowAs == "Free") button.Background = new SolidColorBrush(Colors.Transparent);
        }
        var grid = new Grid { CornerRadius = new CornerRadius(6) };
        if (timed) grid.Height = Math.Max(20, height);
        grid.Children.Add(button);
        if (IsTentative(item) && !accessibility.HighContrast)
        {
            var hatching = new Canvas { IsHitTestVisible = false };
            hatching.SizeChanged += (_, _) =>
            {
                hatching.Children.Clear();
                hatching.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, hatching.ActualWidth, hatching.ActualHeight) };
                for (double x = -hatching.ActualHeight; x < hatching.ActualWidth; x += 10)
                    hatching.Children.Add(new Line
                    {
                        X1 = x, Y1 = hatching.ActualHeight, X2 = x + hatching.ActualHeight, Y2 = 0,
                        Stroke = new SolidColorBrush(accent), StrokeThickness = 1, Opacity = .12
                    });
            };
            grid.Children.Insert(0, hatching);
        }
        grid.Children.Add(new Border
        {
            Width = 4, Background = new SolidColorBrush(accessibility.HighContrast ? Colors.Transparent : accent),
            HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6, 0, 0, 6), IsHitTestVisible = false
        });
        if (data.JoinUrl != null)
        {
            var join = new Button
            {
                Content = new FontIcon { Glyph = "\uE714", FontSize = compact ? 12 : 16 },
                Padding = new Thickness(compact ? 3 : 7), MinHeight = 0, MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, compact ? 0 : 4, 4, 0)
            };
            AutomationProperties.SetName(join, "Join " + data.Subject);
            ToolTipService.SetToolTip(join, "Join meeting");
            join.Click += (_, _) => PopupForm.Join(data.JoinUrl);
            grid.Children.Add(join);
        }
        return grid;
    }

    static bool IsTentative(CalendarItem item) => !item.Event.IsOrganizer &&
        (item.Event.ShowAs == "Tentative" || item.Event.Response is "TentativelyAccepted" or "NotResponded");

    Color CategoryColor(CalendarItem item)
    {
        if (item.Event.Category is { } category && categories.TryGetValue(category, out var preset) &&
            preset.StartsWith("Preset", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(preset.AsSpan(6), out var index) && index >= 0 && index < Presets.Length)
        {
            var rgb = uint.Parse(Presets[index], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        return Colors.DodgerBlue;
    }

    MenuFlyout EventMenu(CalendarItem item)
    {
        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var command = new MenuFlyoutItem { Text = text };
            command.Click += (_, _) => action();
            menu.Items.Add(command);
        }
        if (item.Event.JoinUrl is { } link)
        {
            Add("Join meeting", () => PopupForm.Join(link));
            Add("Copy meeting link", () =>
            {
                try
                {
                    var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    package.SetText(link);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                }
                catch (COMException ex) { ShowStatus("Couldn't copy the meeting link: " + ex.Message, false); }
            });
        }
        if (item.Event.WebLink != null || ActiveOpener != EventOpener.Web)
            Add(ActiveOpener == EventOpener.Teams ? "Open in Teams" : "Open in Outlook", () => OpenEvent(item));
        if (item.Event.OrganizerEmail is { } email && !item.Event.IsOrganizer)
            Add("Email organizer", () => PopupForm.OpenUrl("mailto:" + Uri.EscapeDataString(email) + "?subject=" + Uri.EscapeDataString(item.Event.Subject)));
        return menu;
    }

    // Teams is offered only when its desktop app is installed; otherwise a saved Teams choice opens the web.
    string ActiveOpener => opener == EventOpener.Teams && !Program.TeamsAvailable() ? EventOpener.Web : opener;

    void OpenEvent(CalendarItem item)
    {
        if (Program.OpenEvent(item.Event, ActiveOpener) is { } error) ShowStatus(error, false);
    }

    void UpdateClock()
    {
        if (nowLine != null)
        {
            nowLine.Visibility = selected == DateTime.Today ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetTop(nowLine, DateTime.Now.TimeOfDay.TotalHours * CalendarLayout.HourHeight);
        }
        nextEvent = query.Length == 0 ? CalendarLayout.Upcoming(events, DateTime.Now) : null;
        UpNext.Visibility = nextEvent != null && nextEvent.Start - DateTime.Now <= TimeSpan.FromHours(4) ? Visibility.Visible : Visibility.Collapsed;
        if (nextEvent != null)
        {
            var when = nextEvent.Start <= DateTime.Now ? "Now" : $"In {Math.Max(1, (int)Math.Ceiling((nextEvent.Start - DateTime.Now).TotalMinutes))} min";
            UpNext.Content = new TextBlock { Text = $"{when}  -  {nextEvent.Event.Subject}", TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetName(UpNext, (nextEvent.Event.JoinUrl != null ? "Join " : "Open ") + nextEvent.Event.Subject + ", " + when);
        }
    }

    bool SaveSetting(string name, object value)
    {
        try
        {
            using var settings = Registry.CurrentUser.CreateSubKey(settingsKey);
            settings.SetValue(name, value is bool flag ? flag ? 1 : 0 : value);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            ShowStatus("Couldn't save your preference: " + ex.Message, false);
            return false;
        }
    }

    // Built on each open so checks and availability (Teams, docking) are current.
    void OnMoreOpening(object? sender, object args)
    {
        var items = MoreMenu.Items;
        items.Clear();
        MenuFlyoutItemBase Command(string text, Action action, Symbol? icon = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (icon is { } symbol) item.Icon = new SymbolIcon(symbol);
            item.Click += (_, _) => action();
            return item;
        }
        MenuFlyoutItemBase Check(string text, bool on, Action action, bool enabled = true)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = on, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        MenuFlyoutItemBase Radio(string text, string group, bool on, Action action)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = on };
            item.Click += (_, _) => action();
            return item;
        }
        MenuFlyoutSubItem Submenu(string text, params MenuFlyoutItemBase?[] children)
        {
            var submenu = new MenuFlyoutSubItem { Text = text };
            foreach (var child in children) if (child != null) submenu.Items.Add(child);
            return submenu;
        }

        items.Add(Command("Refresh", RequestRefresh, Symbol.Refresh));
        items.Add(Command("Open Outlook on the web", () => PopupForm.OpenUrl("https://outlook.office.com/calendar/")));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Submenu("Dock as sidebar",
            Radio("Left", "Dock", DockSide == "left", () => SetDock("left", DockAutoHide)),
            Radio("Right", "Dock", DockSide == "right", () => SetDock("right", DockAutoHide)),
            Check("Auto-hide", DockAutoHide, () => SetDock(Docked ? DockSide : "right", !DockAutoHide)),
            Docked ? Command("Undock", () => SetDock("", DockAutoHide)) : null));
        items.Add(Check("Keep open", keepOpen, () => SetKeepOpen(!keepOpen)));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Check("Show all-day events", showAllDay, ToggleAllDay));
        items.Add(Submenu("Start week on",
            Radio("Sunday", "WeekStart", !weekStartsMonday, () => SetWeekStartsMonday(false)),
            Radio("Monday", "WeekStart", weekStartsMonday, () => SetWeekStartsMonday(true))));
        items.Add(Check(weekStartsMonday ? "Show ISO week numbers" : "ISO week numbers require Monday",
            showWeekNumbers, ToggleWeekNumbers, enabled: weekStartsMonday));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Submenu("Open events in",
            Radio("Outlook on the web", "EventOpener", ActiveOpener == EventOpener.Web, () => SetOpener(EventOpener.Web)),
            Radio("Outlook Classic", "EventOpener", ActiveOpener == EventOpener.Classic, () => SetOpener(EventOpener.Classic)),
            Program.TeamsAvailable() ? Radio("Teams", "EventOpener", ActiveOpener == EventOpener.Teams, () => SetOpener(EventOpener.Teams)) : null));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Command("About Open Calendar Companion", () => PopupForm.OpenUrl(AppInfo.ProjectUrl)));
    }

    void SetOpener(string value)
    {
        opener = value;
        SaveSetting(OpenerSetting, value);
    }

    void ToggleAllDay()
    {
        // Keep the current visibility if it can't be saved, so it doesn't silently revert on restart.
        if (!SaveSetting("ShowAllDay", !showAllDay)) return;
        showAllDay = !showAllDay;
        Render(false);
    }

    void SetWeekStartsMonday(bool monday)
    {
        if (weekStartsMonday == monday) return;
        weekStartsMonday = monday;
        if (!monday) showWeekNumbers = false;
        SaveSetting("WeekStartsMonday", monday);
        SaveSetting("ShowWeekNumbers", showWeekNumbers);
        DatePicker.FirstDayOfWeek = FirstDayOfWeek;
        Render(false);
        _ = LoadAsync();
    }

    void ToggleWeekNumbers()
    {
        if (!weekStartsMonday) return;
        showWeekNumbers = !showWeekNumbers;
        SaveSetting("ShowWeekNumbers", showWeekNumbers);
        RenderWeek();
    }

    void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!ready) return;
        searchTimer.Stop();
        searchTimer.Start();
    }

    void OnDateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (args.NewDate is { } date && date.Date != selected) SelectDate(date.Date);
    }

    void OnViewChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready) return;
        SaveSetting("View", ViewPicker.SelectedIndex == 1 ? "agenda" : "day");
        Render(true);
    }

    void OnToday(object sender, RoutedEventArgs args) { searchTimer.Stop(); SearchBox.Text = ""; query = ""; SelectDate(DateTime.Today); }
    void OnPreviousWeek(object sender, RoutedEventArgs args) => SelectDate(selected.AddDays(-7));
    void OnNextWeek(object sender, RoutedEventArgs args) => SelectDate(selected.AddDays(7));
    void OnRefresh(object sender, RoutedEventArgs args) => RequestRefresh();
    void OnNewEvent(object sender, RoutedEventArgs args) => Program.NewEvent(ActiveOpener);
    void OnDockButton(object sender, RoutedEventArgs args) => SetDock(Docked ? "" : "right", DockAutoHide);
    void OnUpNext(object sender, RoutedEventArgs args)
    {
        if (nextEvent?.Event.JoinUrl is { } link) PopupForm.Join(link);
        else if (nextEvent != null) OpenEvent(nextEvent);
    }

    void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (control && args.Key == VirtualKey.F) { SearchBox.Focus(FocusState.Keyboard); args.Handled = true; return; }
        if (args.Key == VirtualKey.Escape)
        {
            if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; query = ""; _ = LoadAsync(); }
            else HidePopup();
            args.Handled = true;
        }
        else if (FocusManager.GetFocusedElement(Root.XamlRoot) is not TextBox && !control)
        {
            if (args.Key == VirtualKey.Left) { SelectDate(selected.AddDays(-1)); args.Handled = true; }
            else if (args.Key == VirtualKey.Right) { SelectDate(selected.AddDays(1)); args.Handled = true; }
            else if (args.Key == VirtualKey.T) { OnToday(sender, args); args.Handled = true; }
        }
    }
}
