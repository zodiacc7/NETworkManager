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
    public ObservableCollection<MonitorEvent> MonitorEvents { get; } = new();
    public ObservableCollection<HistoryEntry> HistoryEntries { get; } = new();

    private readonly ScanEngine _engine = new();
    private readonly ScanEngine _monitorEngine = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _monitorTimer;

    private AppSettings _settings = AppSettings.Load();
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _toolCts;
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

        InitializeComponent();
        DataContext = this;

        _monitorTimer = new DispatcherTimer();
        _monitorTimer.Tick += Monitor_Tick;
        _monitorTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.MonitorIntervalSeconds, 3, 600));

        _elapsedTimer.Tick += (_, _) =>
        {
            if (_scanCts is null) return;
            _elapsed = _elapsed.Add(TimeSpan.FromSeconds(1));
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

        BuildCombos();
        LoadSettingsIntoUi();
        ApplyFieldsFromSettings();

        RefreshMetrics();
        RefreshResultsState();
        RefreshMonitorState();
        RefreshHistoryState();
        ApplyLanguage();
        BuildAccentSwatches();
        Navigate(_section);

        _uiReady = true;
        Loaded += (_, _) =>
        {
            TargetsBox.Focus();
            if (_settings.SaveHistory) RefreshHistory();
        };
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
        ExportButton.Visibility = section == "scanner" ? Visibility.Visible : Visibility.Collapsed;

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

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null) return;

        var hosts = ParseHosts(TargetsBox.Text);
        if (!TryParsePorts(PortsBox.Text, out var ports)) return;
        if (hosts.Length == 0 || ports.Count == 0)
        {
            ShowNotice(T("حداقل یک میزبان و یک پورت وارد کنید.", "Enter at least one host and at least one port."), NoticeKind.Warning);
            return;
        }

        HideNotice();

        Results.Clear();
        _checked = 0;
        _open = 0;
        _targets = hosts.Length;
        _total = hosts.Length * ports.Count;
        _elapsed = TimeSpan.Zero;

        var startedAt = DateTime.Now;
        _scanCts = new CancellationTokenSource();
        SetScanningState(true);
        RefreshMetrics();
        RefreshResultsState();

        var concurrency = int.TryParse((ConcurrencyBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var c) ? c : _settings.Concurrency;

        try
        {
            await _engine.RunAsync(hosts, ports, concurrency, _settings.TimeoutMs, result =>
            {
                return Dispatcher.InvokeAsync(() =>
                {
                    Results.Add(result);
                    _checked++;
                    if (result.Status == "Open") _open++;
                    RefreshMetrics();
                    RefreshResultsState();
                }).Task;
            }, _scanCts.Token);

            _elapsedTimer.Stop();
            SetEngineStatus(EngineStatus.Completed);
            ArchiveScan(startedAt, hosts, ports);
            ShowNotice(T($"اسکن کامل شد: {_checked} بررسی، {_open} پورت باز.",
                         $"Scan finished: {_checked} checks, {_open} open ports."), NoticeKind.Success);
        }
        catch (OperationCanceledException)
        {
            _elapsedTimer.Stop();
            SetEngineStatus(EngineStatus.Stopped);
            ShowNotice(T($"اسکن متوقف شد: {_checked} بررسی انجام شده بود.", $"Scan stopped after {_checked} checks."), NoticeKind.Info);
        }
        catch (Exception ex)
        {
            _elapsedTimer.Stop();
            SetEngineStatus(EngineStatus.Error);
            ShowNotice(T($"خطا در اسکن: {ex.Message}", $"Scan failed: {ex.Message}"), NoticeKind.Error);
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
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is null) return;
        SetEngineStatus(EngineStatus.Stopping);
        ShowNotice(T("درخواست توقف ارسال شد.", "Stop requested."), NoticeKind.Info);
        _scanCts.Cancel();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Results.Count == 0)
        {
            ShowNotice(T("نتیجه‌ای برای خروجی گرفتن وجود ندارد.", "There are no results to export yet."), NoticeKind.Warning);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("فایل CSV (*.csv)|*.csv", "CSV file (*.csv)|*.csv"),
            DefaultExt = ".csv",
            FileName = $"networkmanager-results-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dialog.ShowDialog() != true) return;

        var sb = new StringBuilder("Host,Port,Status,LatencyMs,Service,CheckedAt\r\n");
        foreach (var r in Results)
            sb.AppendLine(string.Join(',', Csv(r.Host), r.Port.ToString(CultureInfo.InvariantCulture), r.Status,
                r.LatencyMs.ToString(CultureInfo.InvariantCulture), Csv(r.Service), r.CheckedAt.ToString("O", CultureInfo.InvariantCulture)));

        try
        {
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
            ShowNotice(T($"فایل ذخیره شد: {System.IO.Path.GetFileName(dialog.FileName)}", $"Saved {System.IO.Path.GetFileName(dialog.FileName)}"), NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(T($"ذخیره فایل ناموفق بود: {ex.Message}", $"Could not save the file: {ex.Message}"), NoticeKind.Error);
        }
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private static string[] ParseHosts(string text) => text
        .Split(new[] { ',', ';', '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private bool TryParsePorts(string text, out List<int> ports)
    {
        ports = new List<int>();
        foreach (var part in text.Split(new[] { ',', ';', ' ', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                ShowNotice(T("فهرست پورت‌ها معتبر نیست؛ هر پورت باید عددی بین 1 و 65535 باشد.",
                             "The port list is invalid — every entry must be a number between 1 and 65535."), NoticeKind.Warning);
                return false;
            }

            if (!ports.Contains(port)) ports.Add(port);
        }

        return true;
    }

    private void SetScanningState(bool scanning)
    {
        StartButton.IsEnabled = !scanning;
        StopButton.IsEnabled = scanning;
        TargetsBox.IsEnabled = !scanning;
        PortsBox.IsEnabled = !scanning;
        ConcurrencyBox.IsEnabled = !scanning;
        ExportButton.IsEnabled = !scanning && Results.Count > 0;
        if (scanning)
        {
            _elapsed = TimeSpan.Zero;
            _elapsedTimer.Start();
            SetEngineStatus(EngineStatus.Scanning);
        }
        else
        {
            _elapsedTimer.Stop();
        }
    }

    private enum EngineStatus { Ready, Scanning, Stopping, Completed, Stopped, Error }

    private void SetEngineStatus(EngineStatus status)
    {
        _engineStatus = status;
        EngineState.Text = status switch
        {
            EngineStatus.Scanning => T("در حال اسکن", "Scanning"),
            EngineStatus.Stopping => T("در حال توقف…", "Stopping…"),
            EngineStatus.Completed => T("تکمیل شد", "Completed"),
            EngineStatus.Stopped => T("متوقف شد", "Stopped"),
            EngineStatus.Error => T("خطا", "Error"),
            _ => T("آماده", "Ready")
        };
        EngineDot.SetResourceReference(Ellipse.FillProperty, status switch
        {
            EngineStatus.Scanning or EngineStatus.Stopping => "WarnBrush",
            EngineStatus.Error => "DangerBrush",
            _ => "MintBrush"
        });
    }

    private void RefreshMetrics()
    {
        MetricTargets.Text = _targets.ToString(CultureInfo.InvariantCulture);
        MetricChecked.Text = _checked.ToString(CultureInfo.InvariantCulture);
        MetricOpen.Text = _open.ToString(CultureInfo.InvariantCulture);
        MetricElapsed.Text = _elapsed.ToString(_elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);

        var scanning = _scanCts is not null;
        ScanProgress.Maximum = Math.Max(_total, 1);
        ScanProgress.Value = Math.Min(_checked, _total);
        ScanProgress.Visibility = _total > 0 ? Visibility.Visible : Visibility.Collapsed;

        ProgressLabel.Text = scanning
            ? T($"{_checked} از {_total} بررسی انجام شد", $"{_checked} of {_total} checks completed")
            : _total > 0
                ? T($"آخرین اسکن: {_checked} بررسی در {_elapsed:mm\\:ss}", $"Last scan: {_checked} checks in {_elapsed:mm\\:ss}")
                : T("آماده برای شروع", "Idle — ready to scan");
    }

    private void RefreshResultsState()
    {
        var count = Results.Count;
        ResultsCount.Text = _isPersian
            ? $"{count.ToPersianDigits()} نتیجه"
            : count == 1 ? "1 result" : $"{count} results";

        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0)
        {
            if (_scanCts is not null)
            {
                EmptyTitle.Text = T("در حال اسکن…", "Scanning…");
                EmptyHint.Text = T("نتایج به‌محض پایان هر بررسی نمایش داده می‌شوند.", "Results appear here as soon as each check completes.");
            }
            else
            {
                EmptyTitle.Text = T("هنوز نتیجه‌ای ثبت نشده", "No results yet");
                EmptyHint.Text = T("یک یا چند میزبان مجاز وارد کنید و دکمهٔ شروع اسکن را بزنید.",
                                   "Enter one or more authorized hosts, then start a scan.");
            }
        }

        ExportButton.IsEnabled = _section == "scanner" && _scanCts is null && count > 0;
    }

    // ==================================================================== monitor

    private async void MonitorStart_Click(object sender, RoutedEventArgs e)
    {
        if (_monitorTimer.IsEnabled) return;

        _watchHosts = ParseHosts(MonitorTargetsBox.Text);
        if (!TryParsePorts(MonitorPortsBox.Text, out var list)) return;
        _watchPorts = list.ToArray();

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

        await RunMonitorPassAsync(seed: true);
        _monitorTimer.Interval = TimeSpan.FromSeconds(SelectedInterval());
        _monitorTimer.Start();

        ShowNotice(T($"پایش فعال شد: {_watchHosts.Length} میزبان × {_watchPorts.Length} پورت.",
                     $"Monitoring started: {_watchHosts.Length} hosts × {_watchPorts.Length} ports."), NoticeKind.Info);
    }

    private void MonitorStop_Click(object sender, RoutedEventArgs e) => StopMonitor(notice: true);

    private void StopMonitor(bool notice)
    {
        _monitorTimer.Stop();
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

    private async void Monitor_Tick(object sender, EventArgs e)
    {
        if (_watchBusy) return;
        _watchBusy = true;
        try
        {
            await RunMonitorPassAsync(seed: false);
        }
        catch (Exception ex)
        {
            ShowNotice(T($"خطا در پایش: {ex.Message}", $"Monitor pass failed: {ex.Message}"), NoticeKind.Error);
        }
        finally
        {
            _watchBusy = false;
        }
    }

    private async Task RunMonitorPassAsync(bool seed)
    {
        var results = new List<ScanResult>();
        var gate = new object();

        await _monitorEngine.RunAsync(_watchHosts, _watchPorts, 48, _settings.TimeoutMs,
            result => { lock (gate) results.Add(result); return Task.CompletedTask; },
            CancellationToken.None);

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

    private void ArchiveScan(DateTime startedAt, string[] hosts, List<int> ports)
    {
        if (!_settings.SaveHistory) return;

        var entry = new HistoryEntry
        {
            Id = HistoryStore.NewId(startedAt),
            StartedAt = startedAt,
            FinishedAt = startedAt + _elapsed,
            Hosts = string.Join(',', hosts),
            Ports = string.Join(',', ports),
            Checks = _checked,
            Open = _open,
            Results = Results.ToList()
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

    private void History_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshHistoryState();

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
        for (var i = 0; i < ConcurrencyLevels.Length; i++)
            ConcurrencyBox.Items.Add(new ComboBoxItem { Content = ConcurrencyLevels[i].ToString(CultureInfo.InvariantCulture) });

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
        // Interval labels are the only combo contents that are words rather than numbers.
        foreach (var box in new[] { MonitorIntervalBox, SettingMonitorBox })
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
    }

    private void ApplyFieldsFromSettings()
    {
        TargetsBox.Text = _settings.DefaultHosts;
        PortsBox.Text = _settings.DefaultPorts;
        MonitorPortsBox.Text = _settings.DefaultPorts;
        MonitorTargetsBox.Text = _settings.DefaultHosts;
        SelectByContent(ConcurrencyBox, _settings.Concurrency.ToString(CultureInfo.InvariantCulture));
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

    private void Defaults_SelectionChanged(object sender, SelectionChangedEventArgs e) => CommitDefaults();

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
        ExportButton.Content = T("خروجی CSV", "Export CSV");
        ExportButton.ToolTip = T("ذخیرهٔ نتایج به‌صورت فایل CSV", "Save the current results as a CSV file");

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

        MetricTargetsLabel.Text = T("میزبان‌ها", "TARGETS");
        MetricCheckedLabel.Text = T("بررسی‌شده", "CHECKED");
        MetricOpenLabel.Text = T("پورت‌های باز", "OPEN PORTS");
        MetricElapsedLabel.Text = T("زمان سپری‌شده", "ELAPSED");
        MetricTargetsCaption.Text = T("میزبان‌های این اسکن", "Hosts in this scan");
        MetricCheckedCaption.Text = T("بررسی‌های انجام‌شده", "Completed checks");
        MetricOpenCaption.Text = T("نقاط دسترسی‌پذیر", "Reachable endpoints");
        MetricElapsedCaption.Text = T("مدت زمان اسکن جاری", "Current scan duration");

        TargetsLabel.Text = T("میزبان‌ها / نشانی‌های IP", "TARGET HOSTS / IPs");
        PortsLabel.Text = T("پورت‌ها", "PORTS");
        ConcurrencyLabel.Text = T("هم‌زمانی", "CONCURRENCY");
        StartButton.Content = T("▶  شروع اسکن", "▶  Start Scan");
        StopButton.Content = T("■  توقف", "■  Stop");
        StartButton.ToolTip = T("میان‌بر: Ctrl+Enter", "Shortcut: Ctrl+Enter");
        StopButton.ToolTip = T("میان‌بر: Esc", "Shortcut: Esc");

        ResultsTitle.Text = T("نتایج اسکن", "Scan Results");
        ResultsHint.Text = T("نتایج هم‌زمان با پایان هر بررسی نمایش داده می‌شوند.", "Live results appear here as checks complete.");
        HostColumn.Header = T("میزبان", "HOST");
        PortColumn.Header = T("پورت", "PORT");
        StatusColumn.Header = T("وضعیت", "STATUS");
        LatencyColumn.Header = T("تأخیر", "LATENCY");
        ServiceColumn.Header = T("سرویس", "SERVICE");
        CheckedAtColumn.Header = T("زمان بررسی", "CHECKED AT");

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

        ResultsGrid.Items.Refresh();
        MonitorGrid.Items.Refresh();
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

        if (e.Key == Key.Escape)
        {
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
        _monitorTimer.Stop();
        _elapsedTimer.Stop();
        _clearArmTimer.Stop();
        _scanCts?.Cancel();
        _toolCts?.Cancel();
        CommitDefaults();
        _settings.Save();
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
