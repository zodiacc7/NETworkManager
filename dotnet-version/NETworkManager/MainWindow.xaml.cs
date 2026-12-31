using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NETworkManager.Converters;
using NETworkManager.Models;
using NETworkManager.Services;

namespace NETworkManager;

public partial class MainWindow : Window
{
    // ------------------------------------------------------------------ data
    public ObservableCollection<ScanResult> Results { get; } = new();
    public ObservableCollection<VerifiedProxy> Proxies { get; } = new();
    public ObservableCollection<RuleRow> Rules { get; } = new();
    public ObservableCollection<MonitorEvent> MonitorEvents { get; } = new();
    public ObservableCollection<HistoryEntry> HistoryEntries { get; } = new();

    private readonly ScanEngine _engine = new();
    private readonly ScanEngine _monitorEngine = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _monitorTimer = new();

    private AppSettings _settings = AppSettings.Load();
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _toolCts;
    private CancellationTokenSource? _monitorCts;
    private TimeSpan _elapsed;
    private int _checked, _open, _targets, _total;
    private bool _isPersian;
    private bool _uiReady;
    private bool _suppressEvents;
    private EngineStatus _engineStatus = EngineStatus.Ready;
    private string _section = "scanner";

    // live monitor bookkeeping
    private string[] _watchHosts = Array.Empty<string>();
    private int[] _watchPorts = Array.Empty<int>();
    private HashSet<(string Host, int Port)> _watchOpen = new();
    private int _watchChanges;
    private bool _watchBusy;

    private (string Key, Border Host, TextBlock Icon, TextBlock Text)[] _nav = Array.Empty<(string, Border, TextBlock, TextBlock)>();

    private static readonly (int Seconds, string Fa, string En)[] Intervals =
        { (5, "۵ ثانیه", "5 s"), (15, "۱۵ ثانیه", "15 s"), (30, "۳۰ ثانیه", "30 s"), (60, "۶۰ ثانیه", "1 min"), (300, "۵ دقیقه", "5 min") };

    private static readonly (int Ms, string Label)[] Timeouts = { (1000, "1 s"), (2500, "2.5 s"), (5000, "5 s"), (10000, "10 s") };
    private static readonly int[] ConcurrencyLevels = { 32, 64, 128, 256 };
    private static readonly int[] PortLevels = { 16, 32, 64, 100, 128, 256, 400 };
    private static readonly int[] RoundCounts = { 0, 3, 5, 10, 25, 50 };
    private static readonly int[] HistoryLimits = { 20, 60, 120, 250 };

    private static readonly (ToolKind Kind, string Fa, string En, string TargetFa, string TargetEn, string ArgFa, string ArgEn, string ArgValue, bool NeedsTarget, bool NeedsArg)[] ToolTable =
    {
        (ToolKind.Ping, "پینگ (ICMP)", "Ping (ICMP)", "میزبان یا نشانی IP", "TARGET HOST / IP", "تعداد درخواست", "REPEATS", "4", true, true),
        (ToolKind.Trace, "مسیریاب", "Traceroute", "میزبان یا نشانی IP", "TARGET HOST / IP", "حداکثر پرش", "MAX HOPS", "20", true, true),
        (ToolKind.Dns, "نام‌یابی DNS", "DNS lookup", "نام میزبان یا IP", "HOSTNAME OR IP", "—" , "—", "", true, false),
        (ToolKind.Interfaces, "آداپتورهای این رایانه", "Local adapters", "—", "—", "—", "—", "", false, false),
        (ToolKind.Wol, "فرمان بیدارباش (WOL)", "Wake-on-LAN", "نشانی MAC کارت شبکه", "NETWORK MAC ADDRESS", "آدرس پخش یا پورت", "BROADCAST / PORT", "255.255.255.255", true, true),
    };

    public MainWindow()
    {
        // Apply the saved palette before the window is parsed so nothing paints in the wrong theme.
        ThemeManager.Apply(_settings.Theme, _settings.Accent);
        _isPersian = _settings.Language == "fa";

        CrashLog.Write("window: InitializeComponent");
        InitializeComponent();
        DataContext = this;

        _monitorTimer.Tick += Monitor_Tick;
        _monitorTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.MonitorIntervalSeconds, 3, 600));

        _elapsedTimer.Tick += (_, _) =>
        {
            if (_scanCts is null) return;
            _elapsed = _elapsed.Add(TimeSpan.FromSeconds(1));
            _ramMb = Environment.WorkingSet / 1048576.0;
            EngineRam.Text = $"mem {_ramMb:0} MB";
            if (FooterMem is not null) FooterMem.Text = $"mem {_ramMb:0} MB";
            RefreshMetrics();
        };
        _noticeTimer.Tick += (_, _) => HideNotice();
        _clearArmTimer.Tick += (_, _) =>
        {
            _clearArmTimer.Stop();
            _clearArmed = false;
            HistoryClearButton.Content = T("پاک کردن", "Clear");
        };

        _nav = new[]
        {
            ("scanner", NavScannerHost, NavScannerIcon, NavScannerText),
            ("monitor", NavMonitorHost, NavMonitorIcon, NavMonitorText),
            ("history", NavHistoryHost, NavHistoryIcon, NavHistoryText),
            ("tools", NavToolsHost, NavToolsIcon, NavToolsText),
            ("settings", NavSettingsHost, NavSettingsIcon, NavSettingsText),
        };

        CrashLog.Write("window: settings and theme");
        BuildCombos();
        _methods.AddRange(MethodStore.Load());
        BuildMethodCombo();
        LoadSettingsIntoUi();
        ApplyFieldsFromSettings();

        UpdatePortsCount();
        RefreshQueueRows();

        RefreshMetrics();
        RefreshResultsState();
        RefreshMonitorState();
        RefreshHistoryState();
        CrashLog.Write("window: language and navigation");
        ApplyLanguage();
        BuildAccentSwatches();
        Navigate(_section);

        _uiReady = true;
        Loaded += (_, _) =>
        {
            TargetsBox.Focus();
            if (_settings.SaveHistory) RefreshHistory();
        };

        // CI smoke test: NETWORKMANAGER_SMOKE_EXIT_MS makes the built window close itself, so the
        // workflow can prove the app really reaches the constructed state instead of only compiling.
        if (int.TryParse(Environment.GetEnvironmentVariable("NETWORKMANAGER_SMOKE_EXIT_MS"), out var smokeMs) && smokeMs > 0)
        {
            var smoke = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(smokeMs) };
            smoke.Tick += (_, _) =>
            {
                smoke.Stop();
                // Twice on purpose: once with the empty state the user actually sees first, and once
                // with rows in the grids, because a collapsed table reports a height of zero.
                LogScannerLayout();
                SeedSmokeRows();
                LogScannerLayout();
                CaptureSmokeShot();
                CrashLog.Write($"smoke: constructed and closing after {smokeMs} ms");
                Close();
            };
            smoke.Start();
        }
        CrashLog.Write($"window: constructed (language {_settings.Language}, theme {_settings.Theme}, accent {_settings.Accent})");
    }

    /// <summary>
    /// Reports the real measured geometry of the scanner page, so CI can fail a layout that
    /// squeezes the tables — the defect the old three-card column had, which no compiler can see.
    /// The smoke-test step asserts the line reads "layout: ok".
    /// </summary>
    private void LogScannerLayout()
    {
        static string Px(FrameworkElement? e) => e is null
            ? "-"
            : e.ActualWidth.ToString("0", CultureInfo.InvariantCulture) + "x"
              + e.ActualHeight.ToString("0", CultureInfo.InvariantCulture);

        // ResultsGrid stays hidden until the first row arrives, so the stable signals are the
        // band, the plan form and the area left for the results card after the two bands.
        var bad = new List<string>();
        if (ResultsHost.ActualHeight < 150) bad.Add("results<150");
        if (ResultsArea.ActualHeight < 40) bad.Add("area<40");
        if (ResultsGrid.IsVisible && ResultsGrid.ActualHeight < 60) bad.Add("table<60");
        // The empty state is what the user actually sees before the first row: if its content is
        // taller than the host, it is being clipped by the bands above it.
        if (EmptyContent.IsVisible && EmptyContent.ActualHeight > EmptyState.ActualHeight + 1) bad.Add("empty-clip");
        if (TargetsBox.ActualHeight < 100) bad.Add("targets<100");
        if (TargetsBox.ActualWidth < 180) bad.Add("targets-w<180");
        if (ScannerBand.ActualHeight > 470) bad.Add("band>470");
        if (QueuePanel.Visibility != Visibility.Collapsed) bad.Add("queue-open");

        CrashLog.Write($"layout: {(bad.Count == 0 ? "ok" : "BAD " + string.Join(",", bad))}"
            + $" window={Px(this)} strip={Px(MetricStripHost)} band={Px(ScannerBand)}"
            + $" plan={Px(PlanHost)} options={Px(OptionsHost)} results={Px(ResultsHost)}"
            + $" area={Px(ResultsArea)} table={Px(ResultsGrid)} targets={Px(TargetsBox)}");
    }

    /// <summary>
    /// Fills the two result grids with rows from the RFC 5737 documentation ranges when
    /// NETWORKMANAGER_SMOKE_SEED is set. CI is the only place that asks for this, and it buys two
    /// things the empty window cannot prove: that the table really has height once rows arrive, and
    /// that the screenshot shows the design instead of a placeholder.
    /// </summary>
    private void SeedSmokeRows()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("NETWORKMANAGER_SMOKE_SEED"), out var rows) || rows <= 0)
            return;

        var at = DateTime.Now;
        foreach (var row in new[]
        {
            new ScanResult("198.51.100.24", 8080, "Open", 11.4, "http-proxy", at, "edge", "", "HTTP/1.1 200 OK"),
            new ScanResult("proxy.example.org", 3128, "Open", 24.9, "squid", at.AddSeconds(-3), "web", "203.0.113.7", "Squid/5.7"),
            new ScanResult("203.0.113.51", 1080, "Open", 7.8, "socks5", at.AddSeconds(-6), "socks", "", ""),
            new ScanResult("198.51.100.9", 80, "Closed", 2.1, "", at.AddSeconds(-9), "", "", ""),
            new ScanResult("documentation.example.net", 1080, "Timeout", 5000.0, "", at.AddSeconds(-12), "spare", "", ""),
            new ScanResult("203.0.113.200", 22, "Open", 4.6, "ssh", at.AddSeconds(-15), "lab", "", "SSH-2.0-OpenSSH_9.6"),
            new ScanResult("198.51.100.77", 8888, "Error", 0.0, "", at.AddSeconds(-18), "", "", ""),
        })
        {
            if (Results.Count >= rows) break;
            Results.Add(row);
        }

        foreach (var proxy in new[]
        {
            new VerifiedProxy("198.51.100.24", 8080, "http", "203.0.113.7", 12.8, "ipify", 100, 0, "4/4", at),
            new VerifiedProxy("203.0.113.51", 1080, "socks5", "198.51.100.24", 8.1, "generate_204", 92, 1, "3/4", at),
        })
        {
            if (Proxies.Count >= rows) break;
            Proxies.Add(proxy);
        }

        Rules.Add(new RuleRow("198.51.100.0/24", "80,443,8080", "web", 72));

        // The counters and the empty-state switcher are normally driven by engine events, which a
        // smoke run never raises: refresh them by hand so the screenshot and the table<60 gate see
        // the page the way a finished scan leaves it.
        _targets = 4;
        _total = Results.Count;
        _checked = Results.Count;
        _open = 4;
        _verified = Proxies.Count;
        _round = 1;
        _totalRounds = 1;
        _nextIn = 0;
        _elapsed = TimeSpan.FromSeconds(14);
        RefreshMetrics();
        RefreshResultsState();
        // Visibility changes only reach ActualHeight after a measure/arrange pass, and the smoke
        // tick runs inside one dispatcher turn: lay the tree out now or the gate measures stale zeros.
        UpdateLayout();
        CrashLog.Write($"smoke: seeded {Results.Count} results, {Proxies.Count} proxies");
    }

    /// <summary>
    /// Rasterises the constructed window to a PNG with RenderTargetBitmap. No screen capture and no
    /// desktop session is involved, so this works on a headless CI runner and produces exactly the
    /// pixels WPF lays out — the only honest way to review the design from a build machine.
    /// </summary>
    private void CaptureSmokeShot()
    {
        var path = Environment.GetEnvironmentVariable("NETWORKMANAGER_SMOKE_SHOT");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            const double scale = 1.5; // 96 dpi renders soft on a retina screen; 1.5x stays a small PNG
            var width = (int)Math.Ceiling(ActualWidth * scale);
            var height = (int)Math.Ceiling(ActualHeight * scale);
            if (width < 400 || height < 400)
            {
                CrashLog.Write($"shot: skipped at {width}x{height}");
                return;
            }

            var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(this);

            var full = System.IO.Path.GetFullPath(path); // System.Windows.Shapes.Path shadows Path
            var directory = System.IO.Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(full)) encoder.Save(stream);

            CrashLog.Write($"shot: ok {width}x{height} -> {System.IO.Path.GetFileName(full)}");
        }
        catch (Exception ex)
        {
            // A screenshot must never be the reason a build fails; the layout gate still reports.
            CrashLog.Write($"shot: failed {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ==================================================================== navigation

    private void Nav_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is string key) Navigate(key);
    }

    private void Navigate(string section)
    {
        _section = section;

        PageScanner.Visibility = section == "scanner" ? Visibility.Visible : Visibility.Collapsed;
        PageMonitor.Visibility = section == "monitor" ? Visibility.Visible : Visibility.Collapsed;
        PageHistory.Visibility = section == "history" ? Visibility.Visible : Visibility.Collapsed;
        PageTools.Visibility = section == "tools" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;

        MarkActiveNav();
        ApplySectionHeader();

        if (section == "history") RefreshHistory();
        if (section == "settings") RefreshSettingsUi();
        RefreshResultsState();
    }

    private void MarkActiveNav()
    {
        foreach (var (key, host, icon, text) in _nav)
        {
            var active = key == _section;
            host.Style = (Style)FindResource(active ? "NavItemActive" : "NavItem");
            icon.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentTextBrush" : "MutedDimBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentTextBrush" : "MutedBrush");
            text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void ApplySectionHeader()
    {
        (PageTitle.Text, PageSubtitle.Text) = _section switch
        {
            "monitor" => (T("مانیتور زنده", "Live Monitor"),
                          T("بررسی دوره‌ای میزبان‌ها و ثبت هر تغییر باز/بسته شدن.", "Re-check selected endpoints on a schedule and log every open/close transition.")),
            "history" => (T("تاریخچهٔ اسکن", "Scan History"),
                          T("اسکن‌های کامل‌شدهٔ ذخیره‌شده روی این رایانه.", "Completed scans archived on this machine.")),
            "tools" => (T("ابزارهای شبکه", "Network Tools"),
                        T("پینگ، مسیریاب، نام‌یابی، آداپتورها و فرمان بیدارباش.", "Ping, traceroute, name lookup, adapters and Wake-on-LAN.")),
            "settings" => (T("تنظیمات", "Settings"),
                           T("تم، رنگ تأکید، مقادیر پیش‌فرض و بایگانی اسکن‌ها.", "Theme, accent colour, scanner defaults and the archive.")),
            _ => (T("اسکنر پراکسی", "Proxy Scanner"),
                  T("بررسی سرویس‌های در دسترس در میزبان‌های مجاز شما.", "Discover reachable services across your authorized targets."))
        };
    }

    // ==================================================================== scanner

    private readonly ScanPipeline _pipeline = new();
    private readonly List<ScanMethod> _methods = new();
    private readonly List<TargetRule> _ruleList = new();
    private readonly EndpointStats _stats = new();
    private readonly StringBuilder _logBuilder = new();

    private int _verified, _round, _totalRounds, _nextIn, _droppedPorts, _droppedProxies, _lastAutoExportRound;
    private PipelineOptions? _activeOptions;
    private DateTime _startedAt;
    private double _ramMb;
    private bool _showProxies;

    // MAX_UI_TABLE_ROWS in the Python edition: the grid keeps only the newest rows while the
    // lists below hold everything, so an export never loses data to the view limit.
    private readonly List<ScanResult> _allResults = new();
    private readonly List<VerifiedProxy> _allProxies = new();

    /// <summary>Same four modes as Python's <c>ScanMode</c>, with the hint shown under the combo.</summary>
    private static readonly (ScanModeKind Mode, string Fa, string En, string HintFa, string HintEn)[] ModeTable =
    {
        (ScanModeKind.Pipeline, "لایه‌ای (پورت + پراکسی)", "Pipeline (ports + proxies)",
            "پورت‌های باز همان لحظه به مرحلهٔ اعتبارسنجی پراکسی می‌روند.",
            "Open ports are handed to the proxy stage while stage one is still running."),
        (ScanModeKind.PortOnly, "فقط پورت", "Ports only",
            "فقط پورت‌های باز بررسی می‌شود؛ مرحلهٔ دوم اجرا نمی‌شود.",
            "TCP reachability only — the proxy stage is skipped entirely."),
        (ScanModeKind.ProxyOnly, "فقط پراکسی", "Proxies only",
            "پورت‌ها از پیش باز فرض می‌شوند و فقط اعتبارسنجی پراکسی انجام می‌شود.",
            "Endpoints are assumed open; only the proxy verification runs."),
        (ScanModeKind.Recurring, "دوره‌ای", "Recurring",
            "بعد از هر دور، شمارش معکوس تا دور بعد؛ شاخص پایداری جمع می‌شود.",
            "Repeats the plan after a countdown; stability counters keep accumulating."),
    };

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null) return;

        if (PortSpec.Validate(PortsBox.Text) is { Length: > 0 } badToken)
        {
            ShowNotice(T($"عبارت پورت معتبر نیست: «{badToken}» — عدد ۱ تا ۶۵۵۳۵ یا رنج مثل 1000-1010.",
                         $"Invalid port expression “{badToken}” — use numbers 1-65535 or ranges like 1000-1010."),
                NoticeKind.Warning);
            PortsBox.Focus();
            PortsBox.SelectAll();
            return;
        }

        if (PortsBox.Text.Length > Limits.MaxPortSpec)
        {
            ShowNotice(T($"عبارت پورت بلندتر از {Limits.MaxPortSpec} نویسه است — از متودهای رنج‌دار استفاده کنید.",
                         $"The port expression is longer than {Limits.MaxPortSpec} characters — use a ranged method instead."),
                NoticeKind.Warning);
            return;
        }

        if (TargetsBox.Text.Length > Limits.MaxTargetText)
        {
            ShowNotice(T($"متن میزبان‌ها بلندتر از {Limits.MaxTargetText:N0} نویسه است — آن را به چند بخش تقسیم کنید.",
                         $"Target text exceeds the {Limits.MaxTargetText:N0} character limit — split it into smaller runs."),
                NoticeKind.Warning);
            return;
        }

        var (hosts, _) = TargetSpec.CountPlan(TargetsBox.Text);
        if (hosts > Limits.MaxExpandedTargets)
        {
            ShowNotice(T($"طرح بیش از {Limits.MaxExpandedTargets:N0} میزبان تولید می‌کند — بلوک CIDR را کوچک‌تر کنید.",
                         $"The plan expands past {Limits.MaxExpandedTargets:N0} hosts — narrow the CIDR block."),
                NoticeKind.Warning);
            return;
        }

        var work = BuildWorkItems();
        if (work.Count == 0)
        {
            ShowNotice(T("هیچ ترکیب میزبان و پورتی ساخته نشد؛ میزبان و پورت را بررسی کنید.",
                         "No host × port combination was produced — check the targets and the port expression."),
                NoticeKind.Warning);
            return;
        }

        if (work.Count > MaxWorkItems)
        {
            ShowNotice(T($"این طرح {work.Count:N0} بررسی دارد که از سقف {MaxWorkItems:N0} بیشتر است. رنج را کوچک‌تر کنید.",
                         $"This plan is {work.Count:N0} checks, above the {MaxWorkItems:N0} limit. Narrow the range."),
                NoticeKind.Warning);
            return;
        }

        var options = NewPipelineOptions();
        _activeOptions = options;
        _lastAutoExportRound = 0;
        _startedAt = DateTime.Now;
        HideNotice();
        ResetRunState(work);

        _scanCts = new CancellationTokenSource();
        SetScanningState(true);
        RefreshMetrics();
        RefreshResultsState();
        LogLine(T($"شروع اسکن: {work.Count} بررسی، حالت {T(ModeName(options.Mode), options.Mode.ToString())}",
                  $"Scan started: {work.Count} checks, mode {options.Mode}"));

        var startedAt = _startedAt;
        ScanSummary summary;
        try
        {
            summary = await _pipeline.RunAsync(work, options,
                port => Dispatcher.InvokeAsync(() => OnPortCheck(port)).Task,
                proxy => Dispatcher.InvokeAsync(() => OnProxyCheck(proxy)).Task,
                round => Dispatcher.InvokeAsync(() => OnRound(round)).Task,
                _scanCts.Token);
        }
        catch (OperationCanceledException)
        {
            summary = new ScanSummary(_round, _checked, _open, _verified, TimeSpan.Zero);
        }
        catch (Exception ex)
        {
            SetEngineStatus(EngineStatus.Error);
            LogLine(T("خطا در اسکن: " + ex.Message, "Scan error: " + ex.Message));
            ShowNotice(T($"خطا در اسکن: {ex.Message}", $"Scan failed: {ex.Message}"), NoticeKind.Error);
            summary = new ScanSummary(_round, _checked, _open, _verified, TimeSpan.Zero);
        }
        finally
        {
            _scanCts?.Cancel();
            _scanCts?.Dispose();
            _scanCts = null;
            SetScanningState(false);
            RefreshMetrics();
            RefreshResultsState();
        }

        var elapsed = summary.Elapsed.TotalSeconds > 0 ? summary.Elapsed : _elapsed;
        _elapsed = elapsed;
        SetEngineStatus(EngineStatus.Completed);

        var files = new List<string>();
        if (WriteFilesCheck.IsChecked == true)
            files = ExportService.WriteRun(RunInfo(startedAt, options, summary), _allResults.ToList(), _allProxies.ToList());

        ArchiveScan(startedAt, summary, options);
        RefreshMetrics();
        RefreshResultsState();

        var finished = T($"اسکن کامل شد: {_checked} بررسی، {_open} پورت باز، {_verified} پراکسی معتبر.",
                         $"Scan finished: {_checked} checks, {_open} open ports, {_verified} verified proxies.");
        if (files.Count > 0)
            finished += " " + T("فایل‌ها: ", "Files: ") + string.Join("، ", files.Select(System.IO.Path.GetFileName));
        ShowNotice(finished, NoticeKind.Success);
        LogLine(finished);
    }

    private const int MaxWorkItems = Limits.MaxScanWork;

    /// <summary>
    /// Hosts × ports for the main box plus every queued rule. A target that carries its own port
    /// (<c>1.2.3.4:8080</c>, or a CIDR/range token with <c>:port</c>) is checked on that port only,
    /// exactly like <c>iter_target_combinations</c> in the Python edition.
    /// </summary>
    private List<WorkItem> BuildWorkItems()
    {
        var work = new List<WorkItem>();
        var ports = PortSpec.Parse(PortsBox.Text).ToArray();
        var method = SelectedMethod();
        var methodName = method?.NameEn is { Length: > 0 } en ? en : (method?.Name ?? "Direct");

        foreach (var target in TargetSpec.Parse(TargetsBox.Text))
        {
            var chosen = target.Port is int explicitPort ? new[] { explicitPort } : ports;
            foreach (var port in chosen)
                work.Add(new WorkItem(target.Host, port, "", methodName));
        }

        work.AddRange(MethodStore.Expand(_ruleList, _methods));
        return work;
    }

    private PipelineOptions NewPipelineOptions() => new()
    {
        Mode = SelectedMode(),
        PortTimeoutMs = PositiveTag(PortTimeoutBox, _settings.TimeoutMs),
        ProxyTimeoutMs = PositiveTag(ProxyTimeoutBox, 4500),
        PortConcurrency = PositiveTag(PortConcurrencyBox, _settings.Concurrency),
        ProxyConcurrency = PositiveTag(ProxyConcurrencyBox, 100),
        Protocols = SelectedProtocols(),
        SkipSshBanner = SkipSshCheck.IsChecked == true,
        GrabBanners = BannerCheck.IsChecked == true,
        RoundIntervalSeconds = PositiveTag(IntervalBox, _settings.MonitorIntervalSeconds),
        MaxRounds = IntTag(RoundsBox),
    };

    private ScanRunInfo RunInfo(DateTime startedAt, PipelineOptions options, ScanSummary summary) => new()
    {
        StartedAt = startedAt,
        FinishedAt = DateTime.Now,
        Mode = options.Mode.ToString().ToLowerInvariant(),
        Rules = _ruleList.Count,
        PortsChecked = summary.PortsChecked,
        OpenCount = summary.OpenCount,
        VerifiedCount = summary.Verified,
        RamMb = _ramMb,
        Ports = PortsBox.Text.Trim(),
        Hosts = TargetsBox.Text.Trim().Replace('\r', ' ').Replace('\n', ' ')
    };

    private void ResetRunState(List<WorkItem> work)
    {
        Results.Clear();
        Proxies.Clear();
        _allResults.Clear();
        _allProxies.Clear();
        _droppedPorts = 0;
        _droppedProxies = 0;
        _stats.Clear(); // a run is scored on its own rounds, never on the previous plan
        _checked = 0;
        _open = 0;
        _verified = 0;
        _round = 0;
        _nextIn = 0;
        _totalRounds = SelectedMode() == ScanModeKind.Recurring ? Math.Max(IntTag(RoundsBox), 0) : 1;
        _targets = work.Select(w => w.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _total = work.Count;
        _elapsed = TimeSpan.Zero;
    }

    private void OnPortCheck(PortCheck check)
    {
        var row = new ScanResult(check.Item.Host, check.Item.Port, check.Status, check.TcpMs,
            check.Service, check.At, check.Item.Label, "",
            check.Status == "Open" ? Trim(check.Banner, 60) : "");

        _allResults.Add(row);
        if (Results.Count >= Limits.MaxUiTableRows)
        {
            Results.RemoveAt(0);
            _droppedPorts++;
        }
        Results.Add(row);

        _checked++;
        if (check.Status != "Open") return;
        _open++;

        if (!_showProxies) ResultsGrid.Items.Refresh();
        LogLine(T($"{check.Item.Host}:{check.Item.Port} باز — {check.TcpMs:0.0} ms" +
                  (check.Banner.Length > 0 ? $"  [{Trim(check.Banner, 40)}]" : ""),
                  $"{check.Item.Host}:{check.Item.Port} open — {check.TcpMs:0.0} ms" +
                  (check.Banner.Length > 0 ? $"  [{Trim(check.Banner, 40)}]" : "")));
    }

    private void OnProxyCheck(ProxyCheck check)
    {
        if (check.Verdict is null)
        {
            var stats = _stats.RecordDown(check.Item.Host, check.Item.Port, check.TcpMs);
            if (stats.Changed)
                LogLine(T($"{check.Item.Host}:{check.Item.Port} پراکسی نبود",
                          $"{check.Item.Host}:{check.Item.Port} is not a usable proxy"));
            return;
        }

        var verdict = check.Verdict;
        var record = _stats.RecordUp(check.Item.Host, check.Item.Port, verdict.AvgMs, verdict.Type, verdict.ExitIp);

        for (var i = 0; i < Results.Count; i++)
        {
            var hit = Results[i];
            if (hit.Host != check.Item.Host || hit.Port != check.Item.Port) continue;
            Results[i] = hit with { Exit = verdict.ExitIp };
            if (!_showProxies) ResultsGrid.Items.Refresh();
            break;
        }

        var row = new VerifiedProxy(check.Item.Host, check.Item.Port, verdict.Type, verdict.ExitIp, verdict.AvgMs,
            verdict.Method, record.Record.Stability, record.Record.Flaps, record.Record.Checks, verdict.At);

        var stored = _allProxies.FindIndex(p => p.Host == row.Host && p.Port == row.Port);
        if (stored >= 0) _allProxies[stored] = row;
        else if (_allProxies.Count < Limits.MaxStoredProxies) _allProxies.Add(row);

        var slot = -1;
        for (var i = 0; i < Proxies.Count; i++)
            if (Proxies[i].Host == row.Host && Proxies[i].Port == row.Port) { slot = i; break; }

        if (slot >= 0) Proxies[slot] = row;
        else
        {
            if (Proxies.Count >= Limits.MaxUiTableRows)
            {
                Proxies.RemoveAt(0);
                _droppedProxies++;
            }
            Proxies.Add(row);
        }

        _verified = _allProxies.Count;
        MetricVerified.Text = _verified.ToPersianDigits();
        ProxyCount.Text = _verified.ToPersianDigits();

        if (_showProxies) ProxyGrid.Items.Refresh();
        LogLine(T($"{verdict.Type}✔ {row.Plain} — خروجی {verdict.ExitIp}، {verdict.AvgMs:0.0} ms، پایداری {row.Stability}%",
                  $"{verdict.Type} OK {row.Plain} — exit {verdict.ExitIp}, {verdict.AvgMs:0.0} ms, stability {row.Stability}%"));
    }

    private void OnRound(RoundInfo info)
    {
        _round = info.Round;
        _nextIn = info.SecondsToNext;
        _total = Math.Max(_total, info.PortsChecked);
        _ramMb = Environment.WorkingSet / 1048576.0;
        EngineRound.Text = T($"دور {info.Round}" + (info.TotalRounds > 0 ? $" / {info.TotalRounds}" : ""),
                             $"round {info.Round}" + (info.TotalRounds > 0 ? $" / {info.TotalRounds}" : ""));
        EngineRam.Text = $"mem {_ramMb:0} MB";
        if (info.SecondsToNext > 0)
            ProgressLabel.Text = T($"دور بعد از {info.SecondsToNext} ثانیه…", $"next round in {info.SecondsToNext} s…");

        // Auto-save per round, the way the Python action bar advertises ("auto-saved to disk"),
        // so a recurring run that is stopped mid-way still leaves complete files behind.
        if (WriteFilesCheck.IsChecked == true && info.SecondsToNext == 0 && info.Round > _lastAutoExportRound)
        {
            _lastAutoExportRound = info.Round;
            var plan = _activeOptions;
            if (plan is not null)
            {
                var snapshot = new ScanSummary(info.Round, info.PortsChecked, info.OpenCount, info.Verified, _elapsed);
                var results = _allResults.ToList();
                var proxies = _allProxies.ToList();
                _ = Task.Run(() => ExportService.WriteRun(RunInfo(_startedAt, plan, snapshot), results, proxies));
            }
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is null) return;
        SetEngineStatus(EngineStatus.Stopping);
        ShowNotice(T("درخواست توقف ارسال شد.", "Stop requested."), NoticeKind.Info);
        LogLine(T("درخواست توقف…", "stop requested…"));
        _scanCts.Cancel();
    }

    // ------------------------------------------------------ view switch + log

    private void ViewEndpoints_Click(object sender, RoutedEventArgs e) => ShowResultsView(proxies: false);

    private void ViewProxies_Click(object sender, RoutedEventArgs e) => ShowResultsView(proxies: true);

    private void ShowResultsView(bool proxies)
    {
        _showProxies = proxies;
        ResultsGrid.Visibility = proxies ? Visibility.Collapsed : Visibility.Visible;
        ProxyGrid.Visibility = proxies ? Visibility.Visible : Visibility.Collapsed;
        ViewEndpointsButton.Style = (Style)FindResource(proxies ? "TabButton" : "TabButtonActive");
        ViewProxiesButton.Style = (Style)FindResource(proxies ? "TabButtonActive" : "TabButton");
        ProxyCount.Text = proxies ? ProxyHeaderFor(Proxies.Count) : Proxies.Count.ToPersianDigits();
        ResultsTitle.Text = proxies ? T("پراکسی‌های معتبر", "Verified proxies") : T("نتایج اسکن", "Scan Results");
        ResultsHint.Text = proxies
            ? T("پراکسی‌هایی که مرحلهٔ دوم را با موفقیت رد شدند.", "Endpoints that answered stage two with a real exit address.")
            : T("نتایج هم‌زمان با پایان هر بررسی نمایش داده می‌شوند.", "Live results appear here as checks complete.");
        RefreshResultsState();
    }

    private string ProxyHeaderFor(int count) => _isPersian
        ? $"{count.ToPersianDigits()} پراکسی"
        : count == 1 ? "1 proxy" : $"{count} proxies";

    private void QueueToggle_Click(object sender, RoutedEventArgs e)
    {
        QueuePanel.Visibility = QueuePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        QueueToggleButton.Style = (Style)FindResource(QueuePanel.Visibility == Visibility.Visible ? "TabButtonActive" : "TabButton");
        if (QueuePanel.Visibility == Visibility.Visible) RuleTargetBox.Focus();
    }

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        LogPanel.Visibility = LogPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        LogToggleButton.Style = (Style)FindResource(LogPanel.Visibility == Visibility.Visible ? "TabButtonActive" : "TabButton");
        if (LogPanel.Visibility == Visibility.Visible) LogBox.ScrollToEnd();
    }

    private void LogLine(string text)
    {
        _logBuilder.Append(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ").Append(text).Append("\r\n");
        while (_logBuilder.Length > 120_000)
        {
            var cut = _logBuilder.ToString().IndexOf('\n');
            if (cut < 0) break;
            _logBuilder.Remove(0, cut + 1);
        }

        LogBox.Text = _logBuilder.ToString();
        LogBox.ScrollToEnd();
    }

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    // ------------------------------------------------------------------ exports

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_allResults.Count == 0)
        {
            ShowNotice(T("نتیجه‌ای برای خروجی گرفتن وجود ندارد.", "There are no results to export yet."), NoticeKind.Warning);
            return;
        }

        var name = $"networkmanager-results-{DateTime.Now:yyyyMMdd-HHmm}.csv";
        if (SaveAs(name, ".csv") is not { } path) return;

        if (ExportService.SaveTo(path, ExportService.Csv(_allResults)))
            Done(T($"فایل ذخیره شد: {System.IO.Path.GetFileName(path)}", $"Saved {System.IO.Path.GetFileName(path)}"),
                 T("خروجی CSV نوشته شد.", "CSV export written."));
        else Failed();
    }

    private void ExportProxies_Click(object sender, RoutedEventArgs e)
    {
        if (_allProxies.Count == 0)
        {
            ShowNotice(T("پراکسی معتبری ثبت نشده است.", "No verified proxies to export yet."), NoticeKind.Warning);
            return;
        }

        var name = $"networkmanager-proxies-{DateTime.Now:yyyyMMdd-HHmm}.txt";
        if (SaveAs(name, ".txt") is not { } path) return;

        if (ExportService.SaveTo(path, ExportService.VerifiedList(_allProxies, true)))
            Done(T($"{_allProxies.Count} پراکسی ذخیره شد.", $"Saved {_allProxies.Count} proxies."),
                 T("فهرست پراکسی‌ها نوشته شد.", "Proxy list written."));
        else Failed();
    }

    /// <summary>The two clipboard formats the Python action bar offers: scheme-qualified and raw.</summary>
    private void CopyProxies_Click(object sender, RoutedEventArgs e) => CopyProxies(withScheme: true);

    private void CopyProxiesRaw_Click(object sender, RoutedEventArgs e) => CopyProxies(withScheme: false);

    private void CopyProxies(bool withScheme)
    {
        if (_allProxies.Count == 0)
        {
            ShowNotice(T("پراکسی معتبری برای کپی کردن وجود ندارد.", "There are no verified proxies to copy."), NoticeKind.Warning);
            return;
        }

        try
        {
            Clipboard.SetText(ExportService.VerifiedList(_allProxies, withScheme));
            ShowNotice(withScheme
                ? T($"{_allProxies.Count} پراکسی به شکل type://ip:port کپی شد.",
                    $"{_allProxies.Count} proxies copied as type://ip:port.")
                : T($"{_allProxies.Count} پراکسی خام (ip:port) کپی شد.",
                    $"{_allProxies.Count} proxies copied as ip:port."), NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(T("کپی ناموفق بود: " + ex.Message, "Copy failed: " + ex.Message), NoticeKind.Error);
        }
    }

    private string? SaveAs(string fileName, string extension)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = ExportService.Filter(_isPersian),
            DefaultExt = extension,
            FileName = fileName
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void Done(string persian, string english)
    {
        ShowNotice(T(persian, english), NoticeKind.Success);
        LogLine(T(persian, english));
    }

    private void Failed() => ShowNotice(T("نوشتن فایل ناموفق بود.", "Could not write the file."), NoticeKind.Error);

    private void OpenOutput_Click(object sender, RoutedEventArgs e) => OpenInExplorer(ExportService.OutputDirectory);

    // ---------------------------------------------------------------- methods

    private void BuildMethodCombo()
    {
        _suppressEvents = true;
        var selected = SelectedMethodId();
        MethodBox.Items.Clear();
        MethodBox.Items.Add(new ComboBoxItem
        {
            Content = T("دستی — همان عبارت پایین", "Manual — the expression below"),
            Tag = "",
            ToolTip = T("هیچ متودی اعمال نمی‌شود؛ عبارت پورت تایپ‌شده استفاده می‌شود.",
                        "No method is applied; the typed port expression is used as-is.")
        });
        foreach (var method in _methods)
            MethodBox.Items.Add(new ComboBoxItem { Content = method.Label(_isPersian), Tag = method.Id, ToolTip = method.Detail(_isPersian) });

        var match = MethodBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, selected));
        MethodBox.SelectedItem = match ?? MethodBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
        _suppressEvents = false;
        ShowMethodPorts();
    }

    private string? SelectedMethodId() => (MethodBox.SelectedItem as ComboBoxItem)?.Tag as string;

    private ScanMethod? SelectedMethod() => _methods.FirstOrDefault(m => m.Id == SelectedMethodId());

    private void Method_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressEvents) return;
        ShowMethodPorts();
    }

    private void ShowMethodPorts()
    {
        var method = SelectedMethod();
        if (method is null)
        {
            MethodDescription.Text = T("هر خط یک میزبان، IP، بازیهٔ IPv4 مثل 10.0.0.5-20 یا بلوک CIDR مثل 192.168.1.0/24؛ " +
                                       "نشانی‌های با پورت صریح همان یک پورت را می‌کاوند.",
                                       "One target per line: host, IP, an IPv4 range like 10.0.0.5-20 or a CIDR block like " +
                                       "192.168.1.0/24. An explicit ip:port is checked on that port only.");
            UpdatePortsCount();
            return;
        }

        PortsBox.Text = method.Ports;
        MethodDescription.Text = method.Detail(_isPersian).Length > 0
            ? method.Detail(_isPersian)
            : T("بدون توضیح.", "No description.");
        UpdatePortsCount();
        RefreshQueueRows();
    }

    private void MethodAdd_Click(object sender, RoutedEventArgs e)
    {
        var ports = PortsBox.Text.Trim();
        if (PortSpec.Validate(ports) is { Length: > 0 } bad)
        {
            ShowNotice(T($"قبل از ذخیرهٔ متود، عبارت پورت را درست کنید: «{bad}»",
                         $"Fix the port expression before saving a method: “{bad}”"), NoticeKind.Warning);
            return;
        }

        var summary = PortSpec.Summarize(ports, 4);
        var method = new ScanMethod
        {
            Id = MethodStore.NewId(summary),
            Name = $"متود {_methods.Count + 1} ({summary})",
            NameEn = $"Method {_methods.Count + 1} ({summary})",
            Ports = ports,
            Description = T("ساخته‌شده در نسخهٔ دسکتاپ", "Created in the desktop app"),
            DescriptionEn = "Created in the desktop app"
        };

        _methods.Add(method);
        MethodStore.Save(_methods);
        BuildMethodCombo();
        SelectMethod(method.Id);
        ShowNotice(T($"متود «{method.Name}» ذخیره شد.", $"Saved method “{method.NameEn}”."), NoticeKind.Success);
    }

    private void MethodRemove_Click(object sender, RoutedEventArgs e)
    {
        var method = SelectedMethod();
        if (method is null) return;

        _methods.Remove(method);
        MethodStore.Save(_methods);
        BuildMethodCombo();
        ShowNotice(T($"متود «{method.NameEn}» حذف شد.", $"Deleted method “{method.NameEn}”."), NoticeKind.Info);
    }

    private void MethodReset_Click(object sender, RoutedEventArgs e)
    {
        _methods.Clear();
        _methods.AddRange(MethodStore.Load());
        BuildMethodCombo();
        ShowNotice(T("متودهای پیش‌فرض بازگردانی شد.", "Built-in methods restored."), NoticeKind.Info);
    }

    private void SelectMethod(string id)
    {
        _suppressEvents = true;
        SelectByTag(MethodBox, id);
        _suppressEvents = false;
        ShowMethodPorts();
    }

    // ---------------------------------------------------------------- queue

    private void RuleAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_ruleList.Count >= Limits.MaxRules)
        {
            ShowNotice(T($"صف قواعد پر شده است (سقف {Limits.MaxRules}).", $"The rule queue is full ({Limits.MaxRules})."),
                NoticeKind.Warning);
            return;
        }

        var target = RuleTargetBox.Text.Trim();
        if (target.Length == 0)
        {
            ShowNotice(T("برای افزودن قاعده، یک میزبان وارد کنید.", "Enter a target before adding a rule."), NoticeKind.Warning);
            RuleTargetBox.Focus();
            return;
        }

        var custom = RulePortsBox.Text.Trim();
        if (custom.Length > 0 && PortSpec.Validate(custom) is { Length: > 0 } bad)
        {
            ShowNotice(T($"عبارت پورت قاعده معتبر نیست: «{bad}»", $"The rule's port expression is invalid: “{bad}”"), NoticeKind.Warning);
            RulePortsBox.Focus();
            return;
        }

        _ruleList.Add(new TargetRule
        {
            Target = target,
            CustomPorts = custom,
            MethodId = custom.Length > 0 ? "" : SelectedMethodId() ?? "",
            Label = RuleLabelBox.Text.Trim()
        });

        RuleTargetBox.Clear();
        RulePortsBox.Clear();
        RuleLabelBox.Clear();
        RefreshQueueRows();
        ShowNotice(T("قاعده به صف اضافه شد.", "Rule queued."), NoticeKind.Success);
    }

    private void RuleRemove_Click(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedIndex < 0 || RulesGrid.SelectedIndex >= _ruleList.Count)
        {
            ShowNotice(T("ابتدا یک قاعده را در فهرست انتخاب کنید.", "Select a rule in the list first."), NoticeKind.Warning);
            return;
        }

        _ruleList.RemoveAt(RulesGrid.SelectedIndex);
        RefreshQueueRows();
    }

    private void RuleClear_Click(object sender, RoutedEventArgs e)
    {
        if (_ruleList.Count == 0) return;
        _ruleList.Clear();
        Rules.Clear();
        RefreshQueueRows();
        ShowNotice(T("صف قواعد خالی شد.", "Rule queue cleared."), NoticeKind.Info);
    }

    private void RefreshQueueRows()
    {
        if (QueueSummary is null) return;
        Rules.Clear();
        foreach (var rule in _ruleList)
        {
            var summary = rule.CustomPorts.Length > 0 ? rule.CustomPorts : (_methods.FirstOrDefault(m => m.Id == rule.MethodId)?.Ports ?? "");
            Rules.Add(new RuleRow(rule.Target, PortSpec.Summarize(summary, 3), rule.Label,
                MethodStore.WorkItemCount(rule, _methods)));
        }

        QueueSummary.Text = _ruleList.Count == 0
            ? T("صف خالی است — فقط میزبان‌های بالا اسکن می‌شوند", "Queue is empty — only the targets above are scanned")
            : T($"{_ruleList.Count.ToPersianDigits()} قاعده — {PlanChecks().ToPersianDigits()} بررسی",
                $"{_ruleList.Count} rules — {PlanChecks():N0} checks");
        RuleRemoveButton.IsEnabled = RulesGrid.SelectedIndex >= 0;
        RuleClearButton.IsEnabled = _ruleList.Count > 0;
        RefreshPlanSize();
    }

    /// <summary>Checks the plan costs, without building the work list: hosts × ports plus every rule.</summary>
    private int PlanChecks()
    {
        var (hosts, withPort) = TargetSpec.CountPlan(TargetsBox.Text);
        var ports = Math.Max(PortSpec.Count(PortsBox.Text), 1);
        return withPort + (hosts - withPort) * ports + RuleChecks();
    }

    private int RuleChecks() => _ruleList.Sum(r => MethodStore.WorkItemCount(r, _methods));

    /// <summary>Keeps the targets/total metrics honest while the user edits the plan (idle state only).</summary>
    private void RefreshPlanSize()
    {
        if (_scanCts is not null) return;
        _targets = TargetSpec.Count(TargetsBox.Text);
        _total = PlanChecks();
        MetricTargets.Text = _targets.ToPersianDigits();
        RefreshMetrics();
    }

    private void TargetsBox_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;
        RefreshPlanSize();
    }

    private void RulesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || RuleRemoveButton is null) return;
        RuleRemoveButton.IsEnabled = RulesGrid.SelectedIndex >= 0;
    }

    // ---------------------------------------------------------------- ports

    // XAML raises TextChanged/SelectionChanged *while it is still parsing*: an element that a
    // handler touches may not have been created yet (its generated field is still null), which is
    // why every handler below starts with _uiReady and every refresh helper also null-checks.
    private void PortsBox_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;
        UpdatePortsCount();
    }

    private void UpdatePortsCount()
    {
        if (PortsCount is null) return;
        var ports = PortSpec.Parse(PortsBox.Text);
        var bad = PortSpec.Validate(PortsBox.Text);
        PortsCount.Text = bad is { Length: > 0 }
            ? T($"«{bad}» معتبر نیست", $"“{bad}” is not a valid port")
            : ports.Count == 0
                ? T("هیچ پورتی انتخاب نشده", "No ports selected")
                : T($"{ports.Count.ToPersianDigits()} پورت انتخاب شد", $"{ports.Count} ports selected");
        PortsCount.SetResourceReference(TextBlock.ForegroundProperty,
            bad is { Length: > 0 } || ports.Count == 0 ? "DangerTextBrush" : "MutedBrush");
    }

    // ---------------------------------------------------------------- mode

    private ScanModeKind SelectedMode() => (ModeBox.SelectedItem as ComboBoxItem)?.Tag is ScanModeKind mode ? mode : ScanModeKind.Pipeline;

    private string ModeName(ScanModeKind mode) => ModeTable.First(m => m.Mode == mode).Fa;

    private List<ProxyProtocol> SelectedProtocols()
    {
        var list = new List<ProxyProtocol>();
        if (HttpCheck.IsChecked == true) list.Add(ProxyProtocol.Http);
        if (Socks5Check.IsChecked == true) list.Add(ProxyProtocol.Socks5);
        if (Socks4Check.IsChecked == true) list.Add(ProxyProtocol.Socks4);
        if (list.Count == 0) list.Add(ProxyProtocol.Http);
        return list;
    }

    private static int PositiveTag(ComboBox box, int fallback) => IntTag(box) > 0 ? IntTag(box) : fallback;

    private void SetScanningState(bool scanning)
    {
        StartButton.IsEnabled = !scanning;
        StopButton.IsEnabled = scanning;
        TargetsBox.IsEnabled = !scanning;
        PortsBox.IsEnabled = !scanning;
        MethodBox.IsEnabled = !scanning;
        ModeBox.IsEnabled = !scanning;
        PortTimeoutBox.IsEnabled = !scanning;
        ProxyTimeoutBox.IsEnabled = !scanning;
        PortConcurrencyBox.IsEnabled = !scanning;
        ProxyConcurrencyBox.IsEnabled = !scanning;
        IntervalBox.IsEnabled = !scanning;
        RoundsBox.IsEnabled = !scanning;
        HttpCheck.IsEnabled = !scanning;
        Socks5Check.IsEnabled = !scanning;
        Socks4Check.IsEnabled = !scanning;
        RuleAddButton.IsEnabled = !scanning;
        if (scanning)
        {
            _elapsed = TimeSpan.Zero;
            _elapsedTimer.Start();
            SetEngineStatus(EngineStatus.Scanning);
        }
        else
        {
            _elapsedTimer.Stop();
            _nextIn = 0;
        }
    }

    private enum EngineStatus { Ready, Scanning, Stopping, Completed, Stopped, Error }

    private void SetEngineStatus(EngineStatus status)
    {
        _engineStatus = status;
        // One switch decides wording and colour, so the sidebar widget and the header pill can
        // never disagree. The English caption is uppercased for the pill only: Persian has no case.
        var (persian, english, brush) = status switch
        {
            EngineStatus.Scanning => ("در حال اسکن", "Scanning", "WarnBrush"),
            EngineStatus.Stopping => ("در حال توقف…", "Stopping", "WarnBrush"),
            EngineStatus.Completed => ("تکمیل شد", "Completed", "MintBrush"),
            EngineStatus.Stopped => ("متوقف شد", "Stopped", "MutedBrush"),
            EngineStatus.Error => ("خطا", "Error", "DangerBrush"),
            _ => ("آماده", "Ready", "MintBrush")
        };
        EngineState.Text = T(persian, english);
        EngineDot.SetResourceReference(Ellipse.FillProperty, brush);
        if (RunPillText is null) return;
        RunPillText.Text = T(persian, english.ToUpperInvariant());
        RunPillText.SetResourceReference(TextBlock.ForegroundProperty, brush);
        RunPillDot.SetResourceReference(Ellipse.FillProperty, brush);
    }

    private void RefreshMetrics()
    {
        MetricTargets.Text = _targets.ToPersianDigits();
        MetricChecked.Text = _checked.ToPersianDigits();
        MetricOpen.Text = _open.ToPersianDigits();
        MetricVerified.Text = _verified.ToPersianDigits();
        MetricStability.Text = StabilityText();
        MetricElapsed.Text = _elapsed.ToString(_elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);

        var scanning = _scanCts is not null;
        ScanProgress.Maximum = Math.Max(_total, 1);
        ScanProgress.Value = Math.Min(_checked, _total);
        ScanProgress.Visibility = _total > 0 ? Visibility.Visible : Visibility.Collapsed;

        ProgressLabel.Text = scanning && _nextIn > 0
            ? T($"دور بعد از {_nextIn} ثانیه…", $"next round in {_nextIn} s…")
            : scanning
            ? T($"{_checked} از {_total} بررسی انجام شد", $"{_checked} of {_total} checks completed")
            : _total > 0
                ? T($"آخرین اسکن: {_checked} بررسی در {_elapsed:mm\\:ss}", $"Last scan: {_checked} checks in {_elapsed:mm\\:ss}")
                : T("آماده برای شروع", "Idle — ready to scan");
        RefreshFooter();
    }

    // ==================================================================== footer + live filter

    /// <summary>Substring typed into the header search box; empty means "show everything".</summary>
    private string _filter = "";

    /// <summary>
    /// The bottom line is the instrument panel: engine state, what the last round did, checks per
    /// second, round counter, memory and build. All of it is derived from live counters.
    /// </summary>
    private void RefreshFooter()
    {
        if (FooterState is null || !_uiReady) return;
        var scanning = _scanCts is not null;
        var seconds = Math.Max(_elapsed.TotalSeconds, 0.001);
        FooterState.Text = T($"وضعیت: {EngineState.Text}", $"state: {EngineState.Text.ToLowerInvariant()}")
            + "  ·  "
            + (_total > 0
                ? T($"{_checked} از {_total} بررسی", $"{_checked}/{_total} checks")
                : T("بدون طرح فعال", "no active plan"));
        FooterRate.Text = scanning
            ? T($"{_checked / seconds:0.#}/ثانیه", $"{_checked / seconds:0.#}/s")
            : "0/s";
        FooterRound.Text = T($"دور {_round}" + (_totalRounds > 0 ? $"/{_totalRounds}" : ""),
                             $"round {_round}" + (_totalRounds > 0 ? $"/{_totalRounds}" : ""));
        FooterMem.Text = $"mem {_ramMb:0} MB";
    }

    /// <summary>How many rows survive the filter, shown only while something is hidden.</summary>
    private void UpdateFooterFilterCount()
    {
        if (FooterShown is null || FooterShownSep is null) return;
        var grid = _showProxies ? ProxyGrid : ResultsGrid;
        if (grid is null) return;
        var visible = grid.Items.Count;
        var total = _showProxies ? Proxies.Count : Results.Count;
        if (_filter.Length == 0 || visible >= total)
        {
            FooterShown.Text = "";
            FooterShownSep.Visibility = Visibility.Collapsed;
            return;
        }
        FooterShown.Text = T($"{visible.ToPersianDigits()} از {total.ToPersianDigits()} ردیف",
                             $"{visible}/{total} rows");
        FooterShownSep.Visibility = Visibility.Visible;
    }

    private void SearchBox_Changed(object sender, TextChangedEventArgs e)
    {
        // XAML raises TextChanged while it is still parsing, so the generated field may not be
        // assigned yet — the same trap that once crashed the window at startup.
        if (SearchBox is null) return;
        _filter = SearchBox.Text.Trim();
        if (SearchHint is not null)
            SearchHint.Visibility = _filter.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Filter only the two tables — the plan, the queue and the running scan are untouched.
        if (!_uiReady) return;
        ApplyResultFilter();
    }

    /// <summary>
    /// Applies the header filter to whichever table is on screen. Matching runs on the raw record
    /// (host, port, state, service, protocol, label), never on a caption, so one query works in
    /// both UI languages and in both RTL and LTR.
    /// </summary>
    private void ApplyResultFilter()
    {
        if (!_uiReady) return;
        var f = _filter;
        if (f.Length == 0)
        {
            ResultsGrid.Items.Filter = null;
            ProxyGrid.Items.Filter = null;
        }
        else
        {
            ResultsGrid.Items.Filter = o => o is ScanResult r && Haystack(r).Contains(f, StringComparison.OrdinalIgnoreCase);
            ProxyGrid.Items.Filter = o => o is VerifiedProxy v && Haystack(v).Contains(f, StringComparison.OrdinalIgnoreCase);
        }
        ResultsGrid.Items.Refresh();
        ProxyGrid.Items.Refresh();
        UpdateFooterFilterCount();
    }

    private static string Haystack(ScanResult r) =>
        $"{r.Host}:{r.Port} {r.Status} {r.Service} {r.Label} {r.Exit} {r.Banner}";

    private static string Haystack(VerifiedProxy v) =>
        $"{v.Host}:{v.Port} {v.Type} {v.ExitIp} {v.Method} {v.Checks}";

    /// <summary>Caption above the grids: visible rows, plus a note when the view cap dropped older ones.</summary>
    private void RefreshRowCount()
    {
        var count = _showProxies ? Proxies.Count : Results.Count;
        var stored = _showProxies ? _allProxies.Count : _allResults.Count;
        var dropped = _showProxies ? _droppedProxies : _droppedPorts;
        ProxyCount.Text = _verified.ToPersianDigits();
        ResultsCount.Text = _isPersian
            ? (dropped > 0
                ? $"{stored.ToPersianDigits()} نتیجه، {count.ToPersianDigits()} ردیف آخر نمایش داده می‌شود"
                : $"{count.ToPersianDigits()} نتیجه")
            : dropped > 0
                ? $"{count} of {stored} rows shown"
                : count == 1 ? "1 result" : $"{count} results";
        UpdateFooterFilterCount();
    }

    /// <summary>Mean stability of the endpoints that are currently up — the recurrence score.</summary>
    private string StabilityText()
    {
        var live = _stats.Records.Where(r => r.LastUp).ToList();
        return live.Count == 0
            ? "—"
            : live.Average(r => (double)r.Stability).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// Keeps the two grids, the empty state and its caption in sync with the selected tab —
    /// the endpoints grid and the verified-proxy grid share one empty panel.
    /// </summary>
    private void RefreshResultsState()
    {
        RefreshRowCount();

        var rows = _showProxies ? Proxies.Count : Results.Count;
        ResultsGrid.Visibility = !_showProxies && rows > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProxyGrid.Visibility = _showProxies && rows > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = rows > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (rows > 0) return;

        if (_showProxies)
        {
            EmptyTitle.Text = T("پراکسی معتبری پیدا نشد", "No verified proxies yet");
            EmptyHint.Text = T("هیچ نقطه‌ای مرحلهٔ دوم را رد نکرد — حالت را روی لایه‌ای یا دوره‌ای بگذارید.",
                               "Nothing passed stage two — use the pipeline or recurring mode with HTTP/SOCKS enabled.");
        }
        else if (_scanCts is not null)
        {
            EmptyTitle.Text = T("در حال اسکن…", "Scanning…");
            EmptyHint.Text = T("نتایج به‌محض پایان هر بررسی نمایش داده می‌شوند.", "Results appear as soon as each check completes.");
        }
        else
        {
            EmptyTitle.Text = T("هنوز نتیجه‌ای ثبت نشده", "No results yet");
            EmptyHint.Text = T("یک یا چند میزبان مجاز وارد کنید و دکمهٔ شروع اسکن را بزنید.",
                               "Enter one or more authorized hosts, then start a scan.");
        }
    }

    // ==================================================================== monitor

    private async void MonitorStart_Click(object sender, RoutedEventArgs e)
    {
        if (_monitorTimer.IsEnabled || _watchBusy) return;

        if (PortSpec.Validate(MonitorPortsBox.Text) is { Length: > 0 }) return;
        _watchHosts = MethodStore.SplitTargets(MonitorTargetsBox.Text).ToArray();
        _watchPorts = PortSpec.Parse(MonitorPortsBox.Text).ToArray();

        if (_watchHosts.Length == 0 || _watchPorts.Length == 0)
        {
            ShowNotice(T("برای پایش، حداقل یک میزبان و یک پورت لازم است.", "Monitoring needs at least one host and one port."), NoticeKind.Warning);
            return;
        }

        MonitorEvents.Clear();
        _watchOpen = new HashSet<(string, int)>();
        _watchChanges = 0;
        SetMonitorRunning(true);
        RefreshMonitorState();
        HideNotice();

        var monitorCts = new CancellationTokenSource();
        _monitorCts = monitorCts;
        _watchBusy = true;
        try
        {
            await RunMonitorPassAsync(seed: true, monitorCts.Token);
            if (monitorCts.IsCancellationRequested || !ReferenceEquals(_monitorCts, monitorCts)) return;

            _monitorTimer.Interval = TimeSpan.FromSeconds(SelectedInterval());
            _monitorTimer.Start();
            ShowNotice(T($"پایش فعال شد: {_watchHosts.Length} میزبان × {_watchPorts.Length} پورت.",
                         $"Monitoring started: {_watchHosts.Length} hosts × {_watchPorts.Length} ports."), NoticeKind.Info);
        }
        catch (OperationCanceledException) when (monitorCts.IsCancellationRequested)
        {
            // Stop was requested while the initial baseline was being collected.
        }
        catch (Exception ex)
        {
            StopMonitor(notice: false);
            ShowNotice(T($"خطا در شروع پایش: {ex.Message}", $"Could not start monitor: {ex.Message}"), NoticeKind.Error);
        }
        finally
        {
            _watchBusy = false;
            if (monitorCts.IsCancellationRequested) monitorCts.Dispose();
        }
    }

    private void MonitorStop_Click(object sender, RoutedEventArgs e) => StopMonitor(notice: true);

    private void StopMonitor(bool notice)
    {
        _monitorTimer.Stop();
        var monitorCts = _monitorCts;
        _monitorCts = null;
        monitorCts?.Cancel();
        if (!_watchBusy) monitorCts?.Dispose();
        SetMonitorRunning(false);
        if (notice && _watchHosts.Length > 0)
            ShowNotice(T($"پایش متوقف شد — {_watchChanges} تغییر ثبت شد.", $"Monitoring stopped — {_watchChanges} changes recorded."), NoticeKind.Info);
    }

    private void SetMonitorRunning(bool running)
    {
        MonitorStartButton.IsEnabled = !running;
        MonitorStopButton.IsEnabled = running;
        MonitorTargetsBox.IsEnabled = !running;
        MonitorPortsBox.IsEnabled = !running;
        MonitorIntervalBox.IsEnabled = !running;
    }

    private int SelectedInterval() => (MonitorIntervalBox.SelectedItem as ComboBoxItem)?.Tag is int seconds ? seconds : _settings.MonitorIntervalSeconds;

    private async void Monitor_Tick(object? sender, EventArgs e)
    {
        var monitorCts = _monitorCts;
        if (_watchBusy || monitorCts is null || monitorCts.IsCancellationRequested) return;
        _watchBusy = true;
        try
        {
            await RunMonitorPassAsync(seed: false, monitorCts.Token);
        }
        catch (OperationCanceledException) when (monitorCts.IsCancellationRequested)
        {
            // Stop was requested while this monitoring round was in progress.
        }
        catch (Exception ex)
        {
            ShowNotice(T($"خطا در پایش: {ex.Message}", $"Monitor pass failed: {ex.Message}"), NoticeKind.Error);
        }
        finally
        {
            _watchBusy = false;
            if (monitorCts.IsCancellationRequested) monitorCts.Dispose();
        }
    }

    private async Task RunMonitorPassAsync(bool seed, CancellationToken cancellationToken)
    {
        var results = new List<ScanResult>();
        var gate = new object();

        await _monitorEngine.RunAsync(_watchHosts, _watchPorts, 48, _settings.TimeoutMs,
            result => { lock (gate) results.Add(result); return Task.CompletedTask; },
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var open = new HashSet<(string Host, int Port)>(results
            .Where(r => r.Status == "Open")
            .Select(r => (r.Host.ToLowerInvariant(), r.Port)));

        var stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        if (seed)
        {
            _watchOpen = open;
            AddMonitorEvent(new MonitorEvent(stamp, $"{_watchHosts.Length} × {_watchPorts.Length}", "",
                T("خط پایه", "baseline"), T($"{open.Count} پورت باز", $"{open.Count} open")));
        }
        else
        {
            var index = results.ToDictionary(r => (r.Host.ToLowerInvariant(), r.Port), r => r);
            foreach (var key in open.Where(k => !_watchOpen.Contains(k)))
            {
                var latency = index.TryGetValue(key, out var hit) ? hit.LatencyMs : 0;
                AddMonitorEvent(new MonitorEvent(stamp, $"{key.Host}:{key.Port}", "up",
                    T("باز شد", "opened"), T($"{latency:0.0} ms پاسخ داد", $"answered in {latency:0.0} ms")));
            }

            foreach (var key in _watchOpen.Where(k => !open.Contains(k)))
            {
                var status = index.TryGetValue(key, out var hit) ? hit.Status : "Closed";
                AddMonitorEvent(new MonitorEvent(stamp, $"{key.Host}:{key.Port}", "down",
                    T("بسته شد", "closed"), status == "Timeout" ? T("پاسخی نداد", "no answer") : T("تماس ناموفق", "connection refused")));
            }

            _watchOpen = open;
        }

        MonitorLastCheck.Text = stamp;
        RefreshMonitorState();
    }

    private void AddMonitorEvent(MonitorEvent item)
    {
        MonitorEvents.Insert(0, item);
        while (MonitorEvents.Count > 300) MonitorEvents.RemoveAt(MonitorEvents.Count - 1);
        if (item.ChangeKey.Length > 0) _watchChanges++;
        MonitorChanges.Text = _watchChanges.ToPersianDigits();
    }

    private void MonitorClear_Click(object sender, RoutedEventArgs e)
    {
        MonitorEvents.Clear();
        _watchChanges = 0;
        MonitorChanges.Text = "0";
        MonitorEmpty.Visibility = Visibility.Visible;
        ShowNotice(T("گزارش تغییرات پاک شد.", "Change log cleared."), NoticeKind.Info);
    }

    private void RefreshMonitorState()
    {
        var endpoints = _watchHosts.Length * _watchPorts.Length;
        MonitorEndpoints.Text = endpoints == 0 ? "0" : endpoints.ToPersianDigits();
        MonitorOpen.Text = _watchOpen.Count.ToPersianDigits();
        MonitorEmpty.Visibility = MonitorEvents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MonitorClearButton.IsEnabled = MonitorEvents.Count > 0;
    }

    // ==================================================================== history

    private void ArchiveScan(DateTime startedAt, ScanSummary summary, PipelineOptions options)
    {
        if (!_settings.SaveHistory) return;

        var entry = new HistoryEntry
        {
            Id = HistoryStore.NewId(startedAt),
            StartedAt = startedAt,
            FinishedAt = startedAt + (summary.Elapsed.TotalSeconds > 0 ? summary.Elapsed : _elapsed),
            Hosts = TargetsBox.Text.Trim().Replace(',', ' '),
            Ports = PortSpec.Summarize(PortsBox.Text, 12),
            Checks = summary.PortsChecked,
            Open = summary.OpenCount,
            Verified = summary.Verified,
            Mode = options.Mode.ToString().ToLowerInvariant(),
            Rules = _ruleList.Count,
            Results = Results.ToList(),
            Proxies = Proxies.ToList()
        };

        if (HistoryStore.Save(entry, _settings.HistoryLimit) is not null) RefreshHistory();
    }

    private void RefreshHistory()
    {
        var loaded = HistoryStore.LoadAll(_settings.HistoryLimit);
        var selected = HistoryGrid.SelectedItem as HistoryEntry;

        HistoryEntries.Clear();
        foreach (var entry in loaded) HistoryEntries.Add(entry);

        if (selected is not null)
        {
            var match = HistoryEntries.FirstOrDefault(e => e.Id == selected.Id);
            if (match is not null) HistoryGrid.SelectedItem = match;
        }

        RefreshHistoryState();
    }

    private void RefreshHistoryState()
    {
        var count = HistoryEntries.Count;
        HistoryPath.Text = HistoryStore.FolderPath;
        HistoryEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var selected = HistoryGrid.SelectedItem as HistoryEntry;
        HistoryDetails.Text = selected is null
            ? T($"{count} اسکن ذخیره‌شده", $"{count} saved {(count == 1 ? "scan" : "scans")}")
            : T($"انتخاب: {selected.Hosts} — {selected.Results.Count} نتیجه، {selected.Open} باز",
                $"Selected: {selected.Hosts} — {selected.Results.Count} rows, {selected.Open} open");

        var enabled = selected is not null;
        HistoryLoadButton.IsEnabled = enabled;
        HistoryDeleteButton.IsEnabled = enabled;
        HistoryClearButton.IsEnabled = count > 0;
    }

    private void History_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        RefreshHistoryState();
    }

    private void History_LoadDoubleClick(object sender, MouseButtonEventArgs e) => LoadSelectedScan();

    private void HistoryLoad_Click(object sender, RoutedEventArgs e) => LoadSelectedScan();

    private void LoadSelectedScan()
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry) return;

        Results.Clear();
        foreach (var result in entry.Results) Results.Add(result);

        _targets = entry.HostCount;
        _total = entry.Checks;
        _checked = entry.Checks;
        _open = entry.Open;
        _elapsed = entry.Duration;

        TargetsBox.Text = entry.Hosts;
        PortsBox.Text = entry.Ports;
        _scanCts = null;
        SetScanningState(false);

        Navigate("scanner");
        RefreshMetrics();
        RefreshResultsState();
        ShowNotice(T($"اسکن {entry.StartedText} بارگذاری شد — {entry.Results.Count} نتیجه.",
                     $"Loaded the scan from {entry.StartedText} — {entry.Results.Count} rows."), NoticeKind.Info);
    }

    private void HistoryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry) return;
        if (HistoryStore.Delete(entry.Id))
            ShowNotice(T("اسکن حذف شد.", "Scan deleted."), NoticeKind.Info);
        else
            ShowNotice(T("حذف فایل ممکن نشد.", "The file could not be deleted."), NoticeKind.Error);
        RefreshHistory();
    }

    private void HistoryRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshHistory();
        ShowNotice(T("تاریخچه بازخوانی شد.", "History reloaded."), NoticeKind.Info);
    }

    private void HistoryClear_Click(object sender, RoutedEventArgs e)
    {
        // Two-step confirmation: a modal dialog would be the only interruption in this app.
        if (!_clearArmed)
        {
            _clearArmed = true;
            HistoryClearButton.Content = T("برای تأیید دوباره بزنید", "Click again to confirm");
            _clearArmTimer.Start();
            return;
        }

        _clearArmed = false;
        _clearArmTimer.Stop();
        HistoryClearButton.Content = T("پاک کردن", "Clear");

        var removed = HistoryStore.Clear();
        ShowNotice(T($"{removed} اسکن حذف شد.", $"Deleted {removed} saved scans."), NoticeKind.Info);
        RefreshHistory();
    }

    private bool _clearArmed;
    private readonly DispatcherTimer _clearArmTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private void HistoryFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(HistoryStore.FolderPath);

    // ==================================================================== tools

    private void BuildToolCombo()
    {
        _suppressEvents = true;
        var selected = ToolBox.SelectedIndex;
        ToolBox.Items.Clear();
        for (var i = 0; i < ToolTable.Length; i++)
            ToolBox.Items.Add(new ComboBoxItem { Content = T(ToolTable[i].Fa, ToolTable[i].En), Tag = i });
        ToolBox.SelectedIndex = selected < 0 ? 0 : selected;
        _suppressEvents = false;
        UpdateToolLabels();
    }

    private void Tool_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressEvents) return;
        UpdateToolLabels();
    }

    private void UpdateToolLabels()
    {
        var index = ToolBox.SelectedIndex is >= 0 ? ToolBox.SelectedIndex : 0;
        var spec = ToolTable[index];

        ToolTargetLabel.Text = T(spec.TargetFa, spec.TargetEn);
        ToolArgLabel.Text = T(spec.ArgFa, spec.ArgEn);
        ToolArgBox.Text = spec.ArgValue;
        ToolTargetBox.IsEnabled = spec.NeedsTarget;
        ToolArgBox.IsEnabled = spec.NeedsArg;
        if (!spec.NeedsTarget) ToolTargetBox.Text = "";

        ToolTargetLabel.Visibility = spec.NeedsTarget ? Visibility.Visible : Visibility.Collapsed;
        ToolTargetBox.Visibility = spec.NeedsTarget ? Visibility.Visible : Visibility.Collapsed;
        ToolArgLabel.Visibility = spec.NeedsArg ? Visibility.Visible : Visibility.Collapsed;
        ToolArgBox.Visibility = spec.NeedsArg ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ToolRun_Click(object sender, RoutedEventArgs e)
    {
        if (_toolCts is not null) return;

        var spec = ToolTable[ToolBox.SelectedIndex is >= 0 ? ToolBox.SelectedIndex : 0];
        var target = ToolTargetBox.Text.Trim();

        if (spec.NeedsTarget && target.Length == 0)
        {
            ShowNotice(T("برای اجرای این ابزار یک هدف وارد کنید.", "This tool needs a target."), NoticeKind.Warning);
            ToolTargetBox.Focus();
            return;
        }

        _toolCts = new CancellationTokenSource();
        SetToolRunning(true, target, spec);

        // The console is read-only, so lines are buffered and re-assigned: identical behaviour
        // whether the box accepts user editing or not.
        IProgress<string> log = new Progress<string>(AppendToolOutput);
        AppendToolOutput($"── {T(spec.Fa, spec.En)} {(target.Length > 0 ? target : string.Empty)} · {DateTime.Now:HH:mm:ss} ──");

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await NetworkTools.RunAsync(spec.Kind, target, ToolArgBox.Text, _settings.TimeoutMs, log, _toolCts.Token);
            stopwatch.Stop();
            ToolStatus.Text = T($"پایان در {stopwatch.Elapsed.TotalSeconds:0.0} ثانیه", $"Finished in {stopwatch.Elapsed.TotalSeconds:0.0} s");
            SetEngineStatus(EngineStatus.Completed);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            log.Report(T("— متوقف شد —", "— stopped —"));
            ToolStatus.Text = T("متوقف شد", "Stopped");
            SetEngineStatus(EngineStatus.Stopped);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            log.Report(T($"خطا: {ex.Message}", $"error: {ex.Message}"));
            ToolStatus.Text = T("با خطا متوقف شد", "Failed");
            SetEngineStatus(EngineStatus.Error);
            ShowNotice(T($"ابزار با خطا تمام شد: {ex.Message}", $"Tool failed: {ex.Message}"), NoticeKind.Error);
        }
        finally
        {
            _toolCts?.Dispose();
            _toolCts = null;
            SetToolRunning(false, target, spec);
        }
    }

    private void ToolStop_Click(object sender, RoutedEventArgs e) => _toolCts?.Cancel();

    private readonly StringBuilder _toolOutput = new();

    private void AppendToolOutput(string line)
    {
        _toolOutput.Append(line).Append("\r\n");
        ToolOutputBox.Text = _toolOutput.ToString();
        ToolOutputBox.ScrollToEnd();
    }

    private void SetToolRunning(bool running, string target,
        (ToolKind Kind, string Fa, string En, string TargetFa, string TargetEn, string ArgFa, string ArgEn, string ArgValue, bool NeedsTarget, bool NeedsArg) spec)
    {
        ToolRunButton.IsEnabled = !running;
        ToolStopButton.IsEnabled = running;
        ToolBox.IsEnabled = !running;
        ToolTargetBox.IsEnabled = !running && spec.NeedsTarget;
        ToolArgBox.IsEnabled = !running && spec.NeedsArg;
        ToolOutputTitle.Text = running
            ? T("در حال اجرا…", "Running…")
            : T($"{T(spec.Fa, spec.En)} {(target.Length > 0 ? "→ " + target : string.Empty)}".Trim(), $"{spec.En} {(target.Length > 0 ? "→ " + target : string.Empty)}".Trim());
        if (running) ToolStatus.Text = T("در حال اجرا…", "Running…");
    }

    private void ToolCopy_Click(object sender, RoutedEventArgs e)
    {
        if (ToolOutputBox.Text.Trim().Length == 0)
        {
            ShowNotice(T("خروجی‌ای برای کپی کردن وجود ندارد.", "There is no output to copy yet."), NoticeKind.Warning);
            return;
        }

        try
        {
            Clipboard.SetText(ToolOutputBox.Text);
            ShowNotice(T("خروجی در کلیپ‌بورد کپی شد.", "Output copied to the clipboard."), NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(T("کپی ناموفق بود: " + ex.Message, "Copy failed: " + ex.Message), NoticeKind.Error);
        }
    }

    private void ToolClear_Click(object sender, RoutedEventArgs e)
    {
        _toolOutput.Clear();
        ToolOutputBox.Clear();
        ToolStatus.Text = T("آماده", "Ready");
    }

    // ==================================================================== settings

    private void BuildCombos()
    {
        // ---- scanner plan controls: numbers come from settings, words from ApplyLanguage ----
        foreach (var mode in ModeTable)
            ModeBox.Items.Add(new ComboBoxItem { Content = mode.Fa, Tag = mode.Mode });

        foreach (var (ms, _) in Timeouts)
        {
            PortTimeoutBox.Items.Add(new ComboBoxItem { Content = ms + " ms", Tag = ms });
            ProxyTimeoutBox.Items.Add(new ComboBoxItem { Content = ms + " ms", Tag = ms });
        }

        foreach (var level in PortLevels)
        {
            PortConcurrencyBox.Items.Add(new ComboBoxItem { Content = level.ToString(CultureInfo.InvariantCulture), Tag = level });
            ProxyConcurrencyBox.Items.Add(new ComboBoxItem { Content = level.ToString(CultureInfo.InvariantCulture), Tag = level });
        }

        foreach (var (seconds, fa, _) in Intervals)
            IntervalBox.Items.Add(new ComboBoxItem { Content = fa, Tag = seconds });

        foreach (var rounds in RoundCounts)
            RoundsBox.Items.Add(new ComboBoxItem { Content = rounds.ToString(CultureInfo.InvariantCulture), Tag = rounds });

        foreach (var (seconds, fa, _) in Intervals)
            MonitorIntervalBox.Items.Add(new ComboBoxItem { Content = fa, Tag = seconds });
        foreach (var (seconds, fa, _) in Intervals)
            SettingMonitorBox.Items.Add(new ComboBoxItem { Content = fa, Tag = seconds });

        ToolBox.Items.Clear();

        foreach (var (ms, label) in Timeouts)
            SettingTimeoutBox.Items.Add(new ComboBoxItem { Content = label, Tag = ms });
        foreach (var level in ConcurrencyLevels)
            SettingConcurrencyBox.Items.Add(new ComboBoxItem { Content = level.ToString(CultureInfo.InvariantCulture), Tag = level });
        foreach (var limit in HistoryLimits)
            SettingLimitBox.Items.Add(new ComboBoxItem { Content = limit.ToString(CultureInfo.InvariantCulture), Tag = limit });
    }

    private void RefreshSettingTexts()
    {
        foreach (var item in ModeBox.Items.Cast<ComboBoxItem>())
        {
            if (item.Tag is not ScanModeKind mode) continue;
            var spec = ModeTable.First(m => m.Mode == mode);
            item.Content = _isPersian ? spec.Fa : spec.En;
            item.ToolTip = _isPersian ? spec.HintFa : spec.HintEn;
        }

        foreach (var item in RoundsBox.Items.Cast<ComboBoxItem>())
        {
            if (item.Tag is not int rounds) continue;
            item.Content = rounds == 0 ? T("بی‌نهایت", "Unlimited") : rounds.ToString(CultureInfo.InvariantCulture);
        }

        // Interval labels are the only other combo contents that are words rather than numbers.
        foreach (var box in new[] { IntervalBox, MonitorIntervalBox, SettingMonitorBox })
        {
            foreach (var item in box.Items.Cast<ComboBoxItem>())
            {
                var seconds = item.Tag as int? ?? 0;
                var spec = Intervals.FirstOrDefault(i => i.Seconds == seconds);
                if (spec.Seconds != 0) item.Content = _isPersian ? spec.Fa : spec.En;
            }
        }

        _suppressEvents = true;
        LanguageBox.Items.Clear();
        LanguageBox.Items.Add(new ComboBoxItem { Content = "فارسی", Tag = "fa" });
        LanguageBox.Items.Add(new ComboBoxItem { Content = "English", Tag = "en" });
        LanguageBox.SelectedIndex = _isPersian ? 0 : 1;

        ThemeBox.Items.Clear();
        ThemeBox.Items.Add(new ComboBoxItem { Content = T("تیره", "Dark"), Tag = ThemeManager.DarkMode });
        ThemeBox.Items.Add(new ComboBoxItem { Content = T("روشن", "Light"), Tag = ThemeManager.LightMode });
        SelectByTag(ThemeBox, _settings.Theme);

        SettingHistoryBox.Items.Clear();
        SettingHistoryBox.Items.Add(new ComboBoxItem { Content = T("بله", "On"), Tag = true });
        SettingHistoryBox.Items.Add(new ComboBoxItem { Content = T("خیر", "Off"), Tag = false });
        SelectByTag(SettingHistoryBox, _settings.SaveHistory);
        _suppressEvents = false;
    }

    /// <summary>Picks the combo entry nearest to <paramref name="value"/>; saved settings may be off-step.</summary>
    private static void SelectNearest(ComboBox box, int value)
    {
        var best = box.Items.Cast<ComboBoxItem>().Where(i => i.Tag is int).MinBy(i => Math.Abs((int)i.Tag - value));
        if (best is not null) box.SelectedItem = best;
    }

    /// <summary>
    /// Explains the selected mode and shows only the inputs it uses — the mode hint and the
    /// round controls behave exactly like the Python sidebar.
    /// </summary>
    private void ShowModeHint()
    {
        var spec = ModeTable.First(m => m.Mode == SelectedMode());
        ModeHint.Text = _isPersian ? spec.HintFa : spec.HintEn;

        var recurring = SelectedMode() == ScanModeKind.Recurring;
        foreach (var element in new FrameworkElement[] { RoundsBox, RoundsLabel, IntervalBox, IntervalLabel })
            element.Visibility = recurring ? Visibility.Visible : Visibility.Collapsed;

        // Port-only mode has no stage two, so its options and proxy views are hidden.
        var stageTwo = SelectedMode() != ScanModeKind.PortOnly;
        foreach (var element in new FrameworkElement[]
                 {
                     ProtocolLabel, ProxyTimeoutLabel, ProxyConcurrencyLabel, SkipSshCheck,
                     ViewProxiesButton, ExportProxiesButton, CopyProxiesButton, CopyRawButton
                 })
            element.Visibility = stageTwo ? Visibility.Visible : Visibility.Collapsed;

        if (!stageTwo && _showProxies) ShowResultsView(false);
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressEvents) return;
        ShowModeHint();
    }

    private static void SelectByTag(ComboBox box, object? tag)
    {
        var match = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag));
        if (match is not null) box.SelectedItem = match;
    }

    // Explicit tag helpers: for an unconstrained generic parameter the compiler treats "T?"
    // as "T, maybe null", so a generic accessor cannot hand back a real Nullable<int>/bool.
    private static int IntTag(ComboBox box) => box.SelectedItem is ComboBoxItem { Tag: int value } ? value : 0;

    private static bool? BoolTag(ComboBox box) => box.SelectedItem is ComboBoxItem { Tag: bool value } ? value : null;

    private static string StringTag(ComboBox box, string fallback) => box.SelectedItem is ComboBoxItem { Tag: string value } ? value : fallback;

    private void LoadSettingsIntoUi()
    {
        SettingHostsBox.Text = _settings.DefaultHosts;
        SettingPortsBox.Text = _settings.DefaultPorts;
        SelectByTag(SettingTimeoutBox, _settings.TimeoutMs);
        SelectByTag(SettingConcurrencyBox, _settings.Concurrency);
        SelectByTag(SettingLimitBox, _settings.HistoryLimit);
        SelectByTag(SettingMonitorBox, _settings.MonitorIntervalSeconds);
        SelectByTag(MonitorIntervalBox, _settings.MonitorIntervalSeconds);
        SettingPathBox.Text = AppSettings.FilePath;

        // scanner plan defaults
        SelectNearest(PortTimeoutBox, _settings.TimeoutMs);
        SelectNearest(ProxyTimeoutBox, 4500);
        SelectNearest(PortConcurrencyBox, _settings.Concurrency);
        SelectNearest(ProxyConcurrencyBox, 100);
        SelectByTag(ModeBox, ScanModeKind.Pipeline);
        SelectByTag(RoundsBox, 0);
        SelectNearest(IntervalBox, _settings.MonitorIntervalSeconds);
    }

    private void ApplyFieldsFromSettings()
    {
        // The port expression itself belongs to the selected method; only the hosts and the
        // monitor page take their defaults straight from settings.
        TargetsBox.Text = _settings.DefaultHosts;
        PortsBox.Text = _settings.DefaultPorts;
        MonitorPortsBox.Text = _settings.DefaultPorts;
        MonitorTargetsBox.Text = _settings.DefaultHosts;
        ShowMethodPorts();
    }

    private static void SelectByContent(ComboBox box, string content)
    {
        var match = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Content?.ToString(), content));
        if (match is not null) box.SelectedItem = match;
    }

    private void RefreshSettingsUi()
    {
        SettingPathBox.Text = AppSettings.FilePath;
        BuildAccentSwatches();
    }

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressEvents) return;
        var code = StringTag(LanguageBox, "en");
        _isPersian = code == "fa";
        _settings.Language = code;
        _settings.Save();
        ApplyLanguage();
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _suppressEvents) return;
        var mode = StringTag(ThemeBox, ThemeManager.DarkMode);
        _settings.Theme = mode;
        _settings.Save();
        ApplyTheme();
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = ThemeManager.IsDark ? ThemeManager.LightMode : ThemeManager.DarkMode;
        _settings.Save();
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        ThemeManager.Apply(_settings.Theme, _settings.Accent);
        ThemeManager.ApplyTitleBar(this);
        ThemeButton.Content = ThemeManager.IsDark ? "☀" : "☾";
        BuildAccentSwatches();
        RefreshSettingTexts();
        ApplySectionHeader();
        SetEngineStatus(_engineStatus);
    }

    private void BuildAccentSwatches()
    {
        AccentPanel.Children.Clear();
        foreach (var accent in ThemeManager.Accents)
        {
            var swatch = new Button
            {
                Style = (Style)FindResource("SwatchButton"),
                Background = new BrushConverter().ConvertFrom(accent.Swatch) is Brush brush ? brush : Brushes.Transparent,
                Tag = accent.Id == _settings.Accent ? "selected" : "",
                ToolTip = T(accent.Persian, accent.English),
                FlowDirection = FlowDirection.LeftToRight
            };
            swatch.Click += Accent_Click;
            AccentPanel.Children.Add(swatch);
        }

        AccentName.Text = T("رنگ انتخابی", "Selected colour") + ": " + ThemeManager.AccentName(_settings.Accent, _isPersian);
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _settings.Accent = id;
        _settings.Save();
        ApplyTheme();
        ShowNotice(T("رنگ تأکید تغییر کرد.", "Accent colour updated."), NoticeKind.Success);
    }

    private void Defaults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        CommitDefaults();
    }

    private void Defaults_LostFocus(object sender, RoutedEventArgs e) => CommitDefaults();

    private void CommitDefaults()
    {
        if (!_uiReady || _suppressEvents) return;

        _settings.DefaultHosts = SettingHostsBox.Text.Trim();
        _settings.DefaultPorts = SettingPortsBox.Text.Trim();

        var timeout = IntTag(SettingTimeoutBox);
        if (timeout > 0) _settings.TimeoutMs = timeout;
        var concurrency = IntTag(SettingConcurrencyBox);
        if (concurrency > 0) _settings.Concurrency = concurrency;
        var limit = IntTag(SettingLimitBox);
        if (limit > 0) _settings.HistoryLimit = limit;

        var monitorSeconds = IntTag(SettingMonitorBox);
        if (monitorSeconds > 0)
        {
            _settings.MonitorIntervalSeconds = monitorSeconds;
            SelectByTag(MonitorIntervalBox, monitorSeconds);
            if (_monitorTimer.IsEnabled) _monitorTimer.Interval = TimeSpan.FromSeconds(monitorSeconds);
        }

        if (BoolTag(SettingHistoryBox) is { } saveHistory) _settings.SaveHistory = saveHistory;

        _settings.Save();
    }

    private void ApplyDefaults_Click(object sender, RoutedEventArgs e)
    {
        CommitDefaults();
        ApplyFieldsFromSettings();
        ShowNotice(T("مقادیر پیش‌فرض روی اسکنر و پایشگر اعمال شد.", "Defaults copied into the scanner and the monitor."), NoticeKind.Success);
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.ResetToDefaults();
        _settings.Save();
        _isPersian = _settings.Language == "fa";

        _suppressEvents = true;
        LoadSettingsIntoUi();
        SelectByTag(SettingTimeoutBox, _settings.TimeoutMs);
        SelectByTag(SettingConcurrencyBox, _settings.Concurrency);
        SelectByTag(SettingLimitBox, _settings.HistoryLimit);
        _suppressEvents = false;

        ApplyLanguage();
        ApplyTheme();
        ApplyFieldsFromSettings();
        ShowNotice(T("تنظیمات به حالت اولیه بازگشت.", "Settings restored to their defaults."), NoticeKind.Info);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(AppSettings.RootDirectory);

    private void OpenInExplorer(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotice(T("باز کردن پوشه ممکن نشد: " + ex.Message, "Could not open the folder: " + ex.Message), NoticeKind.Error);
        }
    }

    // ==================================================================== notices

    private enum NoticeKind { Info, Success, Warning, Error }

    private void ShowNotice(string text, NoticeKind kind)
    {
        NoticeText.Text = text;
        if (_uiReady && FooterState is not null)
            FooterState.Text = $"[{DateTime.Now:HH:mm:ss}] {kind switch
            {
                NoticeKind.Error => "error",
                NoticeKind.Warning => "warn",
                NoticeKind.Success => "ok",
                _ => "info"
            }}: {text}";
        var (background, border, foreground) = kind switch
        {
            NoticeKind.Success => ("MintSoftBrush", "MintBrush", "MintTextBrush"),
            NoticeKind.Warning => ("WarnSoftBrush", "WarnBrush", "WarnTextBrush"),
            NoticeKind.Error => ("DangerSoftBrush", "DangerStrongBrush", "DangerTextBrush"),
            _ => ("AccentSoftBrush", "AccentBrush", "AccentTextBrush")
        };

        // Resource references (not brush instances) keep the notice readable after a theme switch.
        Notice.SetResourceReference(Border.BackgroundProperty, background);
        Notice.SetResourceReference(Border.BorderBrushProperty, border);
        NoticeText.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        Notice.Visibility = Visibility.Visible;

        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
    }

    // ==================================================================== language

    private string T(string persian, string english) => _isPersian ? persian : english;

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        _isPersian = !_isPersian;
        _settings.Language = _isPersian ? "fa" : "en";
        _settings.Save();
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        FlowDirection = _isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Locale.Persian = _isPersian;

        Title = T("NETworkManager — اسکنر پراکسی", "NETworkManager — Proxy Scanner");
        LanguageButton.Content = T("English", "فارسی");
        LanguageButton.ToolTip = T("تغییر زبان به انگلیسی", "Switch the interface to Persian");
        ThemeButton.Content = ThemeManager.IsDark ? "☀" : "☾";
        ThemeButton.ToolTip = T("تغییر تم بین تیره و روشن", "Toggle between the dark and light theme");

        BrandSub.Text = T("نسخهٔ دسکتاپ · حرفه‌ای", "PRO · DESKTOP");
        SectionWorkspace.Text = T("فضای کاری", "WORKSPACE");
        SectionTools.Text = T("ابزارها", "TOOLS");
        NavScannerText.Text = T("اسکنر پراکسی", "Proxy Scanner");
        NavMonitorText.Text = T("مانیتور زنده", "Live Monitor");
        NavHistoryText.Text = T("تاریخچهٔ اسکن", "Scan History");
        NavToolsText.Text = T("ابزارهای شبکه", "Network Tools");
        NavSettingsText.Text = T("تنظیمات", "Settings");

        EngineStatusLabel.Text = T("وضعیت موتور", "ENGINE STATUS");
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
            .Split('+')[0] ?? "1.0.0-alpha.1");
        FooterVersion.Text = VersionText.Text;

        // ---- header: live filter + engine pill ----
        SearchHint.Text = T("پالایش ip / پورت / سرویس", "filter ip / port / service");
        SearchBox.ToolTip = T("پالایش زندهٔ جدول‌ها — روی خود اسکن اثری ندارد",
                              "Live filter over the result tables — it never changes the scan");
        SetEngineStatus(_engineStatus);   // repaints the sidebar state and the header pill together
        ApplyResultFilter();

        // ---- KPI strip: the six numbers the Python status bar shows ----
        MetricTargetsLabel.Text = T("میزبان‌ها", "TARGETS");
        MetricCheckedLabel.Text = T("بررسی‌شده", "CHECKED");
        MetricOpenLabel.Text = T("پورت‌های باز", "OPEN PORTS");
        MetricVerifiedLabel.Text = T("پراکسی معتبر", "VERIFIED PROXIES");
        MetricStabilityLabel.Text = T("پایداری", "STABILITY");
        MetricElapsedLabel.Text = T("زمان سپری‌شده", "ELAPSED");
        MetricTargetsCaption.Text = T("میزبان‌های این طرح", "Hosts in this plan");
        MetricCheckedCaption.Text = T("بررسی‌های انجام‌شده", "Completed checks");
        MetricOpenCaption.Text = T("نقاط دسترسی‌پذیر", "Reachable endpoints");
        MetricVerifiedCaption.Text = T("رد شده از مرحلهٔ دوم", "Passed stage two");
        MetricStabilityCaption.Text = T("درصد بالا ماندن در دورها", "Uptime across rounds");
        MetricElapsedCaption.Text = T("مدت زمان اسکن جاری", "Current scan duration");

        // ---- scan plan: editable methods + port expression ----
        PlanTitle.Text = T("طرح اسکن", "Scan plan");
        MethodLabel.Text = T("متود پورت (قابل ویرایش)", "METHOD / PROFILE (EDITABLE)");
        MethodAddButton.ToolTip = T("عبارت پورت زیر را به‌عنوان متود تازه ذخیره کن", "Save the port expression below as a new method");
        MethodRemoveButton.ToolTip = T("حذف متود انتخاب‌شده", "Delete the selected method");
        MethodResetButton.ToolTip = T("بازگردانی متودهای پیش‌فرض", "Restore the built-in methods");
        PortsLabel.Text = T("پورت‌ها (رنج مجاز)", "PORTS (RANGES ALLOWED)");
        TargetsLabel.Text = T("میزبان‌ها / نشانی‌های IP", "TARGET HOSTS / IPs");

        // ---- per-target rules queue ----
        QueueTitle.Text = T("صف قواعد هر میزبان", "Per-target queue");
        QueueHint.Text = T("برای یک میزبان پورت یا متود دیگری انتخاب کنید، بدون ترک صف.",
                           "Give one host a different port set or method without leaving the queue.");
        RuleTargetLabel.Text = T("میزبان", "TARGET");
        RulePortsLabel.Text = T("پورت جایگزین", "PORT OVERRIDE");
        RuleLabelLabel.Text = T("برچسب", "LABEL");
        RuleAddButton.Content = T("افزودن قاعده به صف", "Add rule to queue");
        RuleRemoveButton.Content = T("حذف", "Remove");
        RuleClearButton.Content = T("پاک کردن", "Clear");
        RuleTargetColumn.Header = T("میزبان", "TARGET");
        RulePortsColumn.Header = T("پورت‌ها", "PORTS");
        RuleLabelColumn.Header = T("برچسب", "LABEL");
        RuleCountColumn.Header = T("بررسی", "CHECKS");

        // ---- options: mode, stage-two protocols, timeouts, concurrency, rounds ----
        OptionsTitle.Text = T("گزینه‌های اسکن", "Scan options");
        OptionsHint.Text = T("مرحلهٔ اول پورت را باز می‌کند؛ مرحلهٔ دوم آن را به‌عنوان پراکسی واقعی می‌سنجد.",
                             "Stage one opens the port, stage two checks it as a real proxy.");
        ModeLabel.Text = T("حالت اجرا", "MODE");
        ProtocolLabel.Text = T("پروتکل‌های مرحلهٔ دوم", "STAGE TWO PROTOCOLS");
        SkipSshCheck.Content = T("رد کردن پورت‌های با بنر SSH", "Skip ports with an SSH banner");
        BannerCheck.Content = T("خواندن بنر سرویس", "Read service banners");
        WriteFilesCheck.Content = T("نوشتن فایل‌های نتیجه در پوشهٔ خروجی", "Write result files to the output folder");
        PortTimeoutLabel.Text = T("مهلت پورت", "PORT TIMEOUT");
        ProxyTimeoutLabel.Text = T("مهلت پراکسی", "PROXY TIMEOUT");
        PortConcurrencyLabel.Text = T("هم‌زمانی پورت", "PORT CONCURRENCY");
        ProxyConcurrencyLabel.Text = T("هم‌زمانی پراکسی", "PROXY CONCURRENCY");
        IntervalLabel.Text = T("فاصلهٔ دورها", "ROUND INTERVAL");
        RoundsLabel.Text = T("حداکثر دورها", "MAX ROUNDS");
        SafetyNote.Text = T("فقط سیستم‌هایی را اسکن کنید که مالک آن‌ها هستید یا اجازهٔ آزمون دارید.",
                            "Only scan systems you own or are explicitly authorized to assess.");

        // ---- run controls and exports ----
        StartButton.Content = T("▶  شروع اسکن", "▶  Start Scan");
        StopButton.Content = T("■  توقف", "■  Stop");
        StartButton.ToolTip = T("میان‌بر: Ctrl+Enter", "Shortcut: Ctrl+Enter");
        StopButton.ToolTip = T("میان‌بر: Esc", "Shortcut: Esc");
        ExportCsvButton.Content = T("CSV", "CSV");
        ExportCsvButton.ToolTip = T("ذخیرهٔ همهٔ بررسی‌ها به‌صورت CSV", "Save every check as a CSV file");
        ExportProxiesButton.Content = T("پراکسی‌ها", "Proxies");
        ExportProxiesButton.ToolTip = T("ذخیرهٔ پراکسی‌های معتبر با نشانی کامل", "Save verified proxies with their scheme");
        CopyProxiesButton.Content = T("کپی پراکسی‌ها", "Copy proxies");
        CopyProxiesButton.ToolTip = T("کپی پراکسی‌های معتبر به شکل type://ip:port", "Copy the verified proxies as type://ip:port");
        CopyRawButton.Content = T("کپی خام", "Copy raw");
        CopyRawButton.ToolTip = T("کپی پراکسی‌ها به شکل ip:port بدون type://", "Copy the proxies as ip:port, without the scheme");
        OpenOutputButton.ToolTip = T("باز کردن پوشهٔ خروجی", "Open the output folder");
        LogToggleButton.Content = T("لاگ", "Log");
        LogToggleButton.ToolTip = T("نمایش یا پنهان کردن رویدادهای اسکن", "Show or hide the scan log");
        QueueToggleButton.Content = T("صف قواعد", "Queue");
        QueueToggleButton.ToolTip = T("نمایش یا پنهان کردن صف قواعد هر میزبان", "Show or hide the per-target rule queue");
        ViewEndpointsButton.Content = T("نقطه‌ها", "Endpoints");
        ViewProxiesButton.Content = T("پراکسی معتبر", "Verified proxies");

        // ---- grid headers ----
        HostColumn.Header = T("میزبان", "HOST");
        PortColumn.Header = T("پورت", "PORT");
        StatusColumn.Header = T("وضعیت", "STATUS");
        LatencyColumn.Header = T("تأخیر", "LATENCY");
        ServiceColumn.Header = T("سرویس", "SERVICE");
        ExitColumn.Header = T("خروجی / برچسب", "EXIT / LABEL");
        CheckedAtColumn.Header = T("زمان بررسی", "CHECKED AT");
        ProxyEndpointColumn.Header = T("پراکسی", "PROXY");
        ProxyTypeColumn.Header = T("نوع", "TYPE");
        ProxyExitColumn.Header = T("IP خروجی", "EXIT IP");
        ProxyAvgColumn.Header = T("میانگین", "AVG");
        ProxyStabilityColumn.Header = T("پایداری", "STABILITY");
        ProxyChecksColumn.Header = T("بررسی‌ها", "CHECKS");
        ProxyMethodColumn.Header = T("متود", "METHOD");
        HistoryModeColumn.Header = T("حالت", "MODE");
        HistoryVerifiedColumn.Header = T("پراکسی", "PROXIES");
        HistoryPortsColumn.Header = T("پورت‌ها", "PORTS");

        MonitorTargetsLabel.Text = T("میزبان‌های تحت پایش", "HOSTS TO WATCH");
        MonitorPortsLabel.Text = T("پورت‌ها", "PORTS");
        MonitorIntervalLabel.Text = T("فاصلهٔ بررسی", "INTERVAL");
        MonitorStartButton.Content = T("▶  پایش", "▶  Watch");
        MonitorStopButton.Content = T("■  توقف", "■  Stop");
        MonitorClearButton.Content = T("پاک کردن", "Clear");
        MonitorEndpointsLabel.Text = T("نقاط", "ENDPOINTS");
        MonitorOpenLabel.Text = T("باز", "OPEN NOW");
        MonitorChangesLabel.Text = T("تغییرات", "CHANGES");
        MonitorLastCheckLabel.Text = T("آخرین بررسی", "LAST CHECK");
        MonitorTitle.Text = T("گزارش تغییرات", "Change log");
        MonitorHint.Text = T("هر تغییر وضعیت پورت‌ها اینجا ثبت می‌شود.", "Every open/close transition found while watching.");
        MonitorTimeColumn.Header = T("زمان", "TIME");
        MonitorEndpointColumn.Header = T("نقطه", "ENDPOINT");
        MonitorChangeColumn.Header = T("تغییر", "CHANGE");
        MonitorDetailColumn.Header = T("جزئیات", "DETAIL");
        MonitorEmptyTitle.Text = T("چیزی پایش نمی‌شود", "Nothing is being watched");
        MonitorEmptyHint.Text = T("میزبان‌ها و پورت‌های مورد نظر را انتخاب کنید و پایش را شروع کنید.",
                                  "Pick the hosts and ports to keep an eye on, then start watching.");

        HistoryTitle.Text = T("اسکن‌های ذخیره‌شده", "Saved scans");
        HistoryHint.Text = T("با دوبار کلیک روی یک ردیف، آن اسکن در اسکنر بارگذاری می‌شود.", "Double-click a row to load it back into the scanner.");
        HistoryLoadButton.Content = T("بارگذاری", "Load");
        HistoryDeleteButton.Content = T("حذف", "Delete");
        HistoryRefreshButton.Content = T("↻", "↻");
        HistoryRefreshButton.ToolTip = T("بازخوانی تاریخچه", "Reload the archive");
        HistoryFolderButton.ToolTip = T("باز کردن پوشهٔ بایگانی", "Open the archive folder");
        HistoryClearButton.Content = _clearArmed ? T("برای تأیید دوباره بزنید", "Click again to confirm") : T("پاک کردن", "Clear");
        HistoryStartedColumn.Header = T("شروع", "STARTED");
        HistoryDurationColumn.Header = T("مدت", "DURATION");
        HistoryHostsColumn.Header = T("میزبان", "HOSTS");
        HistoryPortsColumn.Header = T("پورت‌ها", "PORTS");
        HistoryChecksColumn.Header = T("بررسی", "CHECKS");
        HistoryOpenColumn.Header = T("باز", "OPEN");
        HistoryEmptyTitle.Text = T("هنوز اسکنی ذخیره نشده", "No saved scans yet");
        HistoryEmptyHint.Text = T("اسکن‌های کامل‌شده به‌صورت خودکار بایگانی می‌شوند؛ این گزینه در تنظیمات فعال است.",
                                  "Finished scans are archived automatically — the option lives in Settings.");

        ToolKindLabel.Text = T("ابزار", "TOOL");
        ToolRunButton.Content = T("▶  اجرا", "▶  Run");
        ToolCopyButton.Content = T("کپی", "Copy");
        ToolClearButton.Content = T("پاک کردن", "Clear");
        ToolOutputTitle.Text = T("خروجی", "Output");
        ToolStatus.Text = T("آماده", "Ready");

        AppearanceTitle.Text = T("ظاهر", "Appearance");
        AppearanceHint.Text = T("تم و رنگ تأکید بی‌درنگ اعمال می‌شوند و برای اجرای بعد ذخیره می‌شوند.",
                                "Theme and accent colour are applied immediately and remembered for the next start.");
        SettingLanguageLabel.Text = T("زبان رابط", "LANGUAGE");
        SettingThemeLabel.Text = T("تم", "THEME");
        SettingAccentLabel.Text = T("رنگ تأکید", "ACCENT COLOUR");
        DefaultsTitle.Text = T("مقادیر پیش‌فرض اسکنر", "Scanner defaults");
        DefaultsHint.Text = T("روی اسکنر، پایشگر و نشست‌های جدید اعمال می‌شود.", "Applied to the scanner, the monitor and new sessions.");
        SettingHostsLabel.Text = T("میزبان‌های پیش‌فرض", "DEFAULT HOSTS");
        SettingPortsLabel.Text = T("پورت‌های پیش‌فرض", "DEFAULT PORTS");
        SettingTimeoutLabel.Text = T("مهلت اتصال", "TIMEOUT");
        SettingConcurrencyLabel.Text = T("هم‌زمانی", "CONCURRENCY");
        ApplyDefaultsButton.Content = T("اعمال مقادیر پیش‌فرض در اسکنر", "Copy defaults into the scanner");
        DataTitle.Text = T("بایگانی و ذخیره‌سازی", "History & storage");
        DataHint.Text = T("اسکن‌ها به‌صورت فایل JSON نگهداری می‌شوند و هر زمان قابل حذف هستند.",
                          "Scans are kept as JSON files you can copy or delete at any time.");
        SettingHistoryLabel.Text = T("ذخیرهٔ خودکار اسکن‌ها", "SAVE FINISHED SCANS");
        SettingLimitLabel.Text = T("نگهداری آخرین", "KEEP LAST");
        SettingMonitorLabel.Text = T("فاصلهٔ پایش", "MONITOR INTERVAL");
        SettingPathLabel.Text = T("فایل تنظیمات", "SETTINGS FILE");
        OpenFolderButton.Content = T("باز کردن پوشهٔ تنظیمات", "Open settings folder");
        ResetSettingsButton.Content = T("بازگشت به مقادیر اولیه", "Reset to defaults");

        RefreshSettingTexts();
        BuildToolCombo();
        BuildAccentSwatches();
        SetEngineStatus(_engineStatus);
        ApplySectionHeader();
        MarkActiveNav();

        ShowModeHint();
        BuildMethodCombo();
        ShowMethodPorts();

        ResultsGrid.Items.Refresh();
        ProxyGrid.Items.Refresh();
        MonitorGrid.Items.Refresh();
        UpdatePortsCount();
        RefreshQueueRows();

        ShowResultsView(_showProxies);
        RefreshMetrics();
        RefreshResultsState();
        RefreshMonitorState();
        RefreshHistoryState();
    }

    // ==================================================================== window

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        // Console-style navigation: Ctrl+F focuses the header filter, Ctrl+1…5 jump between the
        // five sections, and Esc empties the filter before it falls through to "stop the run".
        if (Keyboard.Modifiers == ModifierKeys.Control && _uiReady)
        {
            if (e.Key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
                e.Handled = true;
                return;
            }
            var slot = e.Key switch
            {
                >= Key.D1 and <= Key.D5 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad5 => e.Key - Key.NumPad1,
                _ => -1,
            };
            if (slot >= 0 && slot < _nav.Length)
            {
                Navigate(_nav[slot].Key);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape)
        {
            if (_uiReady && SearchBox.IsKeyboardFocusWithin)
            {
                if (_filter.Length > 0) SearchBox.Clear();
                else Keyboard.ClearFocus();
                e.Handled = true;
                return;
            }
            if (_scanCts is not null) { Stop_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (_monitorTimer.IsEnabled) { MonitorStop_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (_toolCts is not null) { ToolStop_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (Notice.Visibility == Visibility.Visible) { HideNotice(); e.Handled = true; }
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (_section)
            {
                case "monitor" when !_monitorTimer.IsEnabled: MonitorStart_Click(this, new RoutedEventArgs()); break;
                case "tools" when _toolCts is null: ToolRun_Click(this, new RoutedEventArgs()); break;
                default: if (_scanCts is null) Start_Click(this, new RoutedEventArgs()); break;
            }
            e.Handled = true;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Shutting down must never throw: when the constructor failed, half the fields are null.
        try
        {
            _scanCts?.Cancel();
            _toolCts?.Cancel();
            _activeOptions = null;
            if (_uiReady) CommitDefaults();
            _settings.Save();
        }
        catch (Exception ex)
        {
            CrashLog.Write("closing: " + ex.Message);
        }
        finally
        {
            _monitorTimer.Stop();
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
            _monitorCts = null;
            _elapsedTimer.Stop();
            _noticeTimer.Stop();
            _clearArmTimer.Stop();
        }
        base.OnClosing(e);
    }
}

internal static class DigitExtensions
{
    private static readonly char[] PersianDigits = { '۰', '۱', '۲', '۳', '۴', '۵', '۶', '۷', '۸', '۹' };

    /// <summary>Render a count with Persian digits when the interface is in Persian.</summary>
    public static string ToPersianDigits(this int value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        if (!Converters.Locale.Persian) return text;
        return new string(text.Select(c => char.IsAsciiDigit(c) ? PersianDigits[c - '0'] : c).ToArray());
    }

    public static string ToPersianDigits(this double value, int decimals = 0) =>
        ToPersianDigits((int)Math.Round(value, decimals));
}
