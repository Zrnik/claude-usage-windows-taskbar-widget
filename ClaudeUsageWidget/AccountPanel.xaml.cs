using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClaudeUsageWidgetProvider;

public partial class AccountPanel : UserControl
{
    private static readonly string[] SpinnerFrames = ["|", "/", "—", "\\"];
    private int _spinnerFrame;
    private bool _isLoading;

    private readonly List<(ProgressBar Bar, TextBlock PctText, TextBlock TimeText, Grid Container)> _bars = [];

    internal AccountPanel(ServiceType service)
    {
        InitializeComponent();
        Width = SettingsStore.DefaultTileWidth;
        ServiceIcon.Source = new BitmapImage(new Uri(service switch
        {
            ServiceType.Claude => "pack://application:,,,/Assets/claude-logo.png",
            ServiceType.Codex => "pack://application:,,,/Assets/codex-logo.png",
            ServiceType.Antigravity => "pack://application:,,,/Assets/antigravity-logo.png",
            ServiceType.Toggl => "pack://application:,,,/Assets/toggl-logo.png",
            ServiceType.Jira => "pack://application:,,,/Assets/jira-logo.png",
            _ => "pack://application:,,,/Assets/claude-logo.png"
        }));
        SetShowIcon(SettingsStore.Instance.ShowIcons);
    }

    public void SetShowIcon(bool show)
    {
        ServiceIcon.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        IconColumn.Width = show ? new GridLength(20) : new GridLength(0);
        IconGapColumn.Width = show ? new GridLength(4) : new GridLength(0);
    }

    public void SetTileWidth(double width)
    {
        Width = width;
        // Text scaling is handled by Viewbox wrappers around each TextBlock
        // (see WrapInShrinkingViewbox). The viewbox shrinks text only when it would
        // overflow the available space, so we don't need to recompute anything here.
    }

    /// <summary>
    /// Wraps a TextBlock so it renders at its natural FontSize but visually shrinks
    /// (never grows) when its parent doesn't have enough horizontal room.
    /// </summary>
    private static Viewbox WrapInShrinkingViewbox(TextBlock text, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        return new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
            Child = text
        };
    }

    public void UpdateBars(UsageData data)
    {
        _isLoading = false;

        // Skryté labely vyfiltrovat — uživatel je vypnul v Settings checkboxem.
        var visible = data.Limits
            .Where(l => !SettingsStore.Instance.IsLimitHidden(l.Label))
            .ToList();
        if (visible.Count == 0)
        {
            EnsureBarCount(1);
            var (bar, pctText, timeText, container) = _bars[0];
            bar.Value = 0;
            SetBarColor(GetBarIndicator(bar), 0);
            pctText.Text = "—";
            timeText.Text = "";
            container.ToolTip = null;
            container.Tag = null;
            container.ContextMenu = null;
            return;
        }

        EnsureBarCount(visible.Count);

        for (int i = 0; i < visible.Count; i++)
        {
            var limit = visible[i];
            var (bar, pctText, timeText, container) = _bars[i];

            bar.Value = limit.Utilization;
            SetBarColor(GetBarIndicator(bar), limit.Utilization);

            bool showText = visible.Count <= 4;
            pctText.Text = showText ? $"{limit.Utilization:0}%" : "";
            timeText.Text = showText && RateLimitEntry.HasValidReset(limit.ResetsAt)
                ? TimeFormatter.FormatResetTime(limit.ResetsAt)
                : "";

            container.ToolTip = null;
            container.Tag = null;
            container.ContextMenu = null;
        }
    }

    private TextBlock? _togglLine1;
    private TextBlock? _togglLine2;
    private ProgressBar? _togglBar;
    private TextBlock? _togglBarOverlay;
    private TextBlock? _jiraLine1;
    private TextBlock? _jiraLine2;

    public void UpdateTogglBars(TogglUsageData data)
    {
        _isLoading = false;
        _bars.Clear();
        BarsPanel.RowDefinitions.Clear();
        BarsPanel.Children.Clear();

        // Row layout: month bar | spacer | today bar | "Nd left" line
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // month bar
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Pixel) });
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // today bar
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // line2

        // Build bar
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        bar.Template = CreateBarTemplate();
        double pct = data.TargetCzk > 0
            ? Math.Min(100.0, data.EarnedCzk / data.TargetCzk * 100.0)
            : 0.0;
        bar.Value = pct;

        bool incognito = SettingsStore.Instance.IncognitoMode;
        string barOverlayText;
        if (incognito)
            barOverlayText = data.TargetCzk > 0 ? $"{pct:0}%" : "•••";
        else
            barOverlayText = data.TargetCzk > 0
                ? $"{pct:0}%  {FormatCzk(data.EarnedCzk)} / {FormatCzk(data.TargetCzk)}"
                : $"{FormatCzk(data.EarnedCzk)}  (no target)";
        var barOverlay = new TextBlock
        {
            Text = barOverlayText,
            Foreground = Brushes.White,
            FontSize = 9
        };

        var barContainer = new Grid();
        barContainer.Children.Add(bar);
        barContainer.Children.Add(WrapInShrinkingViewbox(barOverlay));
        Grid.SetRow(barContainer, 0);
        BarsPanel.Children.Add(barContainer);
        _togglBar = bar;
        _togglBarOverlay = barOverlay;
        SetTogglBarColor(GetBarIndicator(bar), data.EarnedCzk, data.TargetCzk);

        // Compute pace info (same formula as PopupWindow)
        var now = DateTimeOffset.Now;
        int wdTotal = Pace.CountWorkingDays(data.MonthStart, data.MonthResetsAt.AddDays(-1));
        int wdRemainingDisplay = (int)Math.Ceiling(Pace.WorkingDaysRemainingFractional(now, data.MonthResetsAt));
        double wdRemainingFractional = Pace.WorkingDaysRemainingFractional(now, data.MonthResetsAt);
        double remaining = Math.Max(0, data.TargetCzk - data.EarnedCzk);
        double impliedRate = (wdTotal > 0 && data.TargetCzk > 0) ? data.TargetCzk / (wdTotal * 8.0) : 0;
        double reqHoursPerDay = (impliedRate > 0 && wdRemainingFractional > 0) ? remaining / (impliedRate * wdRemainingFractional) : 0;

        // Today's progress bar — actual hours worked today vs the ideal hours/day computed above.
        double todayHours = 0;
        var todayDateLocal = DateTimeOffset.Now.Date;
        foreach (var day in data.DailyBreakdown)
            if (day.Date.Date == todayDateLocal) { todayHours = day.Hours; break; }
        double todayTarget = reqHoursPerDay > 0 ? reqHoursPerDay : 8.0;
        double todayPct = todayTarget > 0 ? Math.Min(100.0, todayHours / todayTarget * 100.0) : 0;

        // Special states override the bar text
        string todayText;
        if (data.TargetCzk <= 0)
            todayText = $"Today: {todayHours:0.#}h  (no monthly target)";
        else if (remaining <= 0)
            todayText = $"✓ Target reached · {todayHours:0.#}h today";
        else if (wdRemainingFractional <= 0)
            todayText = $"Month over · {todayHours:0.#}h today";
        else
            todayText = $"Today: {todayHours:0.#}h / {todayTarget:0.#}h";

        var todayBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = todayPct };
        todayBar.Template = CreateBarTemplate();
        var todayOverlay = new TextBlock
        {
            Text = todayText,
            Foreground = Brushes.White,
            FontSize = 9
        };
        var todayContainer = new Grid();
        todayContainer.Children.Add(todayBar);
        todayContainer.Children.Add(WrapInShrinkingViewbox(todayOverlay));
        Grid.SetRow(todayContainer, 2);
        BarsPanel.Children.Add(todayContainer);
        SetTodayBarColor(GetBarIndicator(todayBar), todayHours, todayTarget);
        _togglLine1 = todayOverlay; // keep reference for spinner/error handlers

        string line2;
        if (wdRemainingFractional > 0 && remaining > 0 && data.TargetCzk > 0)
        {
            double perDay = remaining / wdRemainingFractional;
            line2 = incognito
                ? $"{wdRemainingDisplay}d left"
                : $"{wdRemainingDisplay}d left · {FormatCzk(perDay)}/day";
        }
        else
        {
            line2 = $"{data.HoursWorked:0.#}h worked this month";
        }

        var line2Block = new TextBlock
        {
            Text = line2,
            Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99)),
            FontSize = 9
        };
        var line2Vb = WrapInShrinkingViewbox(line2Block);
        Grid.SetRow(line2Vb, 3);
        BarsPanel.Children.Add(line2Vb);
        _togglLine2 = line2Block;
    }

    private static void SetTodayBarColor(Border? indicator, double hours, double target)
    {
        if (indicator == null) return;
        string color;
        if (target <= 0) color = "#888888";
        else if (hours >= target) color = "#2196F3";       // blue — daily goal met
        else if (hours >= target * 0.5) color = "#4CAF50"; // green — past halfway
        else color = "#FF9800";                            // orange — early in day
        indicator.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    public void UpdateJiraBars(JiraUsageData data)
    {
        _isLoading = false;
        _bars.Clear();
        BarsPanel.RowDefinitions.Clear();
        BarsPanel.Children.Clear();

        // Layout: bar | spacer | line1 | line2
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Pixel) });
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Compute "my" stats for the progress bar
        int myTotal = data.MyByCategory.Values.Sum();
        int myDone = data.MyByCategory.TryGetValue("done", out var d) ? d : 0;
        double pct = myTotal > 0 ? Math.Min(100.0, myDone * 100.0 / myTotal) : 0;

        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = pct };
        bar.Template = CreateBarTemplate();

        var barOverlay = new TextBlock
        {
            Text = myTotal > 0
                ? $"{myDone}/{myTotal} done · {data.MyDoneStoryPoints:0.#}/{data.MyStoryPoints:0.#} SP"
                : "No assigned issues",
            Foreground = Brushes.White,
            FontSize = 9
        };

        var barContainer = new Grid();
        barContainer.Children.Add(bar);
        barContainer.Children.Add(WrapInShrinkingViewbox(barOverlay));
        Grid.SetRow(barContainer, 0);
        BarsPanel.Children.Add(barContainer);
        SetJiraBarColor(GetBarIndicator(bar), pct, myTotal);

        // Line 1: status breakdown
        int todo = data.MyByCategory.TryGetValue("new", out var n) ? n : 0;
        int inprog = data.MyByCategory.TryGetValue("indeterminate", out var i) ? i : 0;
        string line1 = myTotal > 0
            ? $"{todo} todo · {inprog} doing · {myDone} done"
            : $"Project: {data.ProjectKey}";
        var line1Block = new TextBlock
        {
            Text = line1,
            Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            FontSize = 9
        };
        var jiraLine1Vb = WrapInShrinkingViewbox(line1Block);
        Grid.SetRow(jiraLine1Vb, 2);
        BarsPanel.Children.Add(jiraLine1Vb);
        _jiraLine1 = line1Block;

        // Line 2: ranking position
        string line2;
        Color line2Color;
        if (data.MyRank > 0 && data.DeveloperRanking.Count > 1)
        {
            line2 = $"#{data.MyRank} of {data.DeveloperRanking.Count}";
            line2Color = data.MyRank == 1
                ? Color.FromRgb(0xFF, 0xC1, 0x07)            // gold
                : data.MyRank <= data.DeveloperRanking.Count / 2
                    ? Color.FromRgb(0x4C, 0xAF, 0x50)        // top half: green
                    : Color.FromRgb(0xFF, 0x98, 0x00);       // bottom half: orange
        }
        else
        {
            line2 = data.Me?.DisplayName ?? "—";
            line2Color = Color.FromRgb(0x99, 0x99, 0x99);
        }
        var line2Block = new TextBlock
        {
            Text = line2,
            Foreground = new SolidColorBrush(line2Color),
            FontSize = 9
        };
        var jiraLine2Vb = WrapInShrinkingViewbox(line2Block);
        Grid.SetRow(jiraLine2Vb, 3);
        BarsPanel.Children.Add(jiraLine2Vb);
        _jiraLine2 = line2Block;
    }

    private static void SetJiraBarColor(Border? indicator, double pct, int total)
    {
        if (indicator == null) return;
        string color;
        if (total <= 0) color = "#888888";
        else if (pct >= 100) color = "#2196F3";          // blue — done
        else if (pct >= 50) color = "#4CAF50";           // green — making progress
        else color = "#FF9800";                          // orange — early
        indicator.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    private static string FormatCzk(double czk)
    {
        if (czk >= 1_000_000) return $"{czk / 1_000_000.0:0.#}M Kč";
        if (czk >= 10_000) return $"{czk / 1000.0:0}k Kč";
        if (czk >= 1000) return $"{czk / 1000.0:0.#}k Kč";
        return $"{czk:0} Kč";
    }

    private static void SetTogglBarColor(Border? indicator, double earned, double target)
    {
        if (indicator == null) return;
        // Toggl: green while building toward target, blue when target reached/exceeded
        string color;
        if (target <= 0) color = "#888888";
        else if (earned >= target) color = "#2196F3"; // blue — goal reached
        else color = "#4CAF50";                        // green — in progress
        indicator.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    public void ShowLoadingState()
    {
        _isLoading = true;
        EnsureBarCount(2);
        foreach (var (bar, pctText, timeText, container) in _bars)
        {
            bar.Value = 0;
            container.ToolTip = null;
            container.ContextMenu = null;
            pctText.Text = SpinnerFrames[_spinnerFrame];
            timeText.Text = "";
        }
    }

    public void AdvanceSpinner()
    {
        if (!_isLoading) return;
        _spinnerFrame = (_spinnerFrame + 1) % SpinnerFrames.Length;
        foreach (var (_, pctText, _, _) in _bars)
            pctText.Text = SpinnerFrames[_spinnerFrame];
    }

    public void ClearSpinner()
    {
        foreach (var (_, pctText, timeText, _) in _bars)
        {
            pctText.Text = "";
            timeText.Text = "";
        }
    }

    public void ShowErrorState(string? errorMessage = null)
    {
        _isLoading = false;
        EnsureBarCount(Math.Max(_bars.Count, 2));
        var maroon = new SolidColorBrush(Colors.Maroon);
        foreach (var (bar, pctText, timeText, container) in _bars)
        {
            bar.Value = 100;
            var ind = GetBarIndicator(bar);
            if (ind != null) ind.Background = maroon;
            pctText.Foreground = Brushes.White;
            pctText.Text = "Error";
            timeText.Text = "";

            if (!string.IsNullOrEmpty(errorMessage))
            {
                container.ToolTip = errorMessage;
                container.Tag = errorMessage;
                container.ContextMenu = CreateCopyErrorMenu(errorMessage);
            }
            else
            {
                container.ToolTip = null;
                container.Tag = null;
                container.ContextMenu = null;
            }
        }
    }

    private static ContextMenu CreateCopyErrorMenu(string error)
    {
        var menu = new ContextMenu();
        var item = new MenuItem { Header = "Copy error" };
        item.Click += (_, _) => Clipboard.SetText(error);
        menu.Items.Add(item);
        return menu;
    }

    public void RefreshText(UsageData? lastUsage)
    {
        if (_isLoading || lastUsage == null) return;
        var visible = lastUsage.Limits
            .Where(l => !SettingsStore.Instance.IsLimitHidden(l.Label))
            .ToList();
        if (visible.Count == 0) return;
        bool showText = visible.Count <= 4;
        for (int i = 0; i < visible.Count && i < _bars.Count; i++)
        {
            var limit = visible[i];
            _bars[i].PctText.Text = showText ? $"{limit.Utilization:0}%" : "";
            _bars[i].TimeText.Text = showText && RateLimitEntry.HasValidReset(limit.ResetsAt)
                ? TimeFormatter.FormatResetTime(limit.ResetsAt)
                : "";
            _bars[i].Container.ToolTip = null;
        }
    }

    private void EnsureBarCount(int count)
    {
        // Remove excess bars
        while (_bars.Count > count)
        {
            BarsPanel.Children.RemoveAt(BarsPanel.Children.Count - 1);
            _bars.RemoveAt(_bars.Count - 1);
        }

        // Add missing bars
        while (_bars.Count < count)
        {
            var entry = CreateBarEntry();
            _bars.Add(entry);
            BarsPanel.Children.Add(entry.Container);
        }

        // Rebuild row definitions: bar* / spacing / bar* / spacing / bar*
        double spacing = count <= 2 ? 5 : count <= 4 ? 3 : 2;
        BarsPanel.RowDefinitions.Clear();
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
                BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(spacing, GridUnitType.Pixel) });
            BarsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            int row = i == 0 ? 0 : i * 2; // bar rows: 0, 2, 4, ...
            Grid.SetRow(_bars[i].Container, row);
        }
    }

    private (ProgressBar Bar, TextBlock PctText, TextBlock TimeText, Grid Container) CreateBarEntry()
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        bar.Template = CreateBarTemplate();

        // Overlay grid: [0..35%] pct right-aligned | [55%..100%] time left-aligned
        var overlay = new Grid();
        overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35, GridUnitType.Star) });
        overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20, GridUnitType.Star) });
        overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45, GridUnitType.Star) });

        var pctText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 9
        };
        var pctVb = WrapInShrinkingViewbox(pctText, HorizontalAlignment.Right);
        Grid.SetColumn(pctVb, 0);

        var timeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 9
        };
        var timeVb = WrapInShrinkingViewbox(timeText, HorizontalAlignment.Left);
        Grid.SetColumn(timeVb, 2);

        overlay.Children.Add(pctVb);
        overlay.Children.Add(timeVb);

        var container = new Grid();
        container.Children.Add(bar);
        container.Children.Add(overlay);

        return (bar, pctText, timeText, container);
    }

    private static ControlTemplate CreateBarTemplate()
    {
        var template = new ControlTemplate(typeof(ProgressBar));

        var gridFactory = new FrameworkElementFactory(typeof(Grid));

        var bgFactory = new FrameworkElementFactory(typeof(Border));
        bgFactory.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)));
        bgFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));

        var trackFactory = new FrameworkElementFactory(typeof(Border));
        trackFactory.Name = "PART_Track";

        var indicatorFactory = new FrameworkElementFactory(typeof(Border));
        indicatorFactory.Name = "PART_Indicator";
        indicatorFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        indicatorFactory.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50)));
        indicatorFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));

        gridFactory.AppendChild(bgFactory);
        gridFactory.AppendChild(trackFactory);
        gridFactory.AppendChild(indicatorFactory);

        template.VisualTree = gridFactory;
        return template;
    }

    private static void SetBarColor(Border? indicator, double utilization)
    {
        if (indicator == null) return;
        var color = utilization >= 100 ? "#F44336"
            : utilization >= 90 ? "#9C27B0"
            : utilization >= 75 ? "#FF9800"
            : "#4CAF50";
        indicator.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    private static Border? GetBarIndicator(ProgressBar bar)
    {
        bar.ApplyTemplate();
        return bar.Template.FindName("PART_Indicator", bar) as Border;
    }
}
