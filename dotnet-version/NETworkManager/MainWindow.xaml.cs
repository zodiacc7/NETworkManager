using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NETworkManager.Converters;
using NETworkManager.Models;
using NETworkManager.Services;

namespace NETworkManager;

public partial class MainWindow : Window
{
    public ObservableCollection<ScanResult> Results { get; } = new();

    private readonly ScanEngine _engine = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };

    private CancellationTokenSource? _scanCts;
    private TimeSpan _elapsed;
    private int _checked, _open, _targets, _total;
    private bool _isPersian;
    private EngineStatus _engineStatus = EngineStatus.Ready;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _elapsedTimer.Tick += (_, _) =>
        {
            if (_scanCts is null) return;
            _elapsed = _elapsed.Add(TimeSpan.FromSeconds(1));
            RefreshMetrics();
        };
        _noticeTimer.Tick += (_, _) => HideNotice();

        RefreshMetrics();
        RefreshResultsState();
        ApplyLanguage();

        Loaded += (_, _) => TargetsBox.Focus();
    }

    // ------------------------------------------------------------------ scan

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null) return;

        var hosts = TargetsBox.Text
            .Split(new[] { ',', ';', '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var ports = new List<int>();
        foreach (var part in PortsBox.Text.Split(new[] { ',', ';', ' ', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                ShowNotice(T("فهرست پورت‌ها معتبر نیست؛ هر پورت باید عددی بین 1 و 65535 باشد.",
                             "The port list is invalid — every entry must be a number between 1 and 65535."), NoticeKind.Warning);
                PortsBox.Focus();
                PortsBox.SelectAll();
                return;
            }

            if (!ports.Contains(port)) ports.Add(port);
        }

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

        _scanCts = new CancellationTokenSource();
        SetScanningState(true);
        RefreshMetrics();
        RefreshResultsState();

        var concurrency = int.TryParse((ConcurrencyBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var c) ? c : 128;

        try
        {
            await _engine.RunAsync(hosts, ports, concurrency, 2500, result =>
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
            ShowNotice(T($"اسکن کامل شد: {_checked} بررسی، {_open} پورت باز.",
                         $"Scan finished: {_checked} checks, {_open} open ports."), NoticeKind.Success);
        }
        catch (OperationCanceledException)
        {
            _elapsedTimer.Stop();
            SetEngineStatus(EngineStatus.Stopped);
            ShowNotice(T($"اسکن متوقف شد: {_checked} بررسی انجام شده بود.",
                         $"Scan stopped after {_checked} checks."), NoticeKind.Info);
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
            ShowNotice(T($"فایل ذخیره شد: {Path.GetFileName(dialog.FileName)}",
                         $"Saved {Path.GetFileName(dialog.FileName)}"), NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(T($"ذخیره فایل ناموفق بود: {ex.Message}", $"Could not save the file: {ex.Message}"), NoticeKind.Error);
        }
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    // ------------------------------------------------------------------ state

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
        EngineDot.Fill = (Brush)FindResource(status switch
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
            ? $"{count} نتیجه"
            : count == 1 ? "1 result" : $"{count} results";

        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0)
        {
            if (_scanCts is not null)
            {
                EmptyTitle.Text = T("در حال اسکن…", "Scanning…");
                EmptyHint.Text = T("نتایج به‌محض پایان هر بررسی نمایش داده می‌شوند.",
                                   "Results appear here as soon as each check completes.");
            }
            else
            {
                EmptyTitle.Text = T("هنوز نتیجه‌ای ثبت نشده", "No results yet");
                EmptyHint.Text = T("یک یا چند میزبان مجاز وارد کنید و دکمهٔ شروع اسکن را بزنید.",
                                   "Enter one or more authorized hosts, then start a scan.");
            }
        }

        ExportButton.IsEnabled = _scanCts is null && count > 0;
    }

    // --------------------------------------------------------------- notices

    private enum NoticeKind { Info, Success, Warning, Error }

    private void ShowNotice(string text, NoticeKind kind)
    {
        NoticeText.Text = text;
        var (background, border, foreground) = kind switch
        {
            NoticeKind.Success => ("MintSoftBrush", "MintBrush", "MintBrush"),
            NoticeKind.Warning => ("WarnSoftBrush", "WarnBrush", "WarnBrush"),
            NoticeKind.Error => ("DangerSoftBrush", "DangerBrush", "DangerBrush"),
            _ => ("AccentSoftBrush", "AccentBrush", "AccentTextBrush")
        };
        Notice.Background = (Brush)FindResource(background);
        Notice.BorderBrush = (Brush)FindResource(border);
        NoticeText.Foreground = (Brush)FindResource(foreground);
        Notice.Visibility = Visibility.Visible;

        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------- localization

    private string T(string persian, string english) => _isPersian ? persian : english;

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        _isPersian = !_isPersian;
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        FlowDirection = _isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        StatusTextConverter.Persian = _isPersian;
        ServiceTextConverter.Persian = _isPersian;

        Title = T("NETworkManager — اسکنر پراکسی", "NETworkManager — Proxy Scanner");
        LanguageButton.Content = T("English", "فارسی");
        LanguageButton.ToolTip = T("تغییر زبان به انگلیسی", "Switch the interface to Persian");
        ExportButton.Content = T("خروجی CSV", "Export CSV");
        ExportButton.ToolTip = T("ذخیرهٔ نتایج به‌صورت فایل CSV", "Save the current results as a CSV file");

        BrandSub.Text = T("نسخهٔ دسکتاپ · حرفه‌ای", "PRO · DESKTOP");
        SectionWorkspace.Text = T("فضای کاری", "WORKSPACE");
        SectionTools.Text = T("ابزارها", "TOOLS");
        NavScanner.Text = T("اسکنر پراکسی", "Proxy Scanner");
        NavMonitorText.Text = T("مانیتور زنده", "Live Monitor");
        NavHistoryText.Text = T("تاریخچهٔ اسکن", "Scan History");
        NavToolsText.Text = T("ابزارهای شبکه", "Network Tools");
        NavSettingsText.Text = T("تنظیمات", "Settings");

        var soon = T("در نسخهٔ آلفای بعدی فعال می‌شود.", "Available in a later alpha build.");
        NavMonitor.ToolTip = soon;
        NavHistory.ToolTip = soon;
        NavTools.ToolTip = soon;
        NavSettings.ToolTip = soon;

        EngineStatusLabel.Text = T("وضعیت موتور", "ENGINE STATUS");
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
            .Split('+')[0] ?? "1.0.0-alpha.1");

        PageTitle.Text = T("اسکنر پراکسی", "Proxy Scanner");
        PageSubtitle.Text = T("بررسی سرویس‌های در دسترس در میزبان‌های مجاز شما.",
                              "Discover reachable services across your authorized targets.");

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

        ResultsTitle.Text = T("نتایج اسکن", "Scan Results");
        ResultsHint.Text = T("نتایج هم‌زمان با پایان هر بررسی نمایش داده می‌شوند.",
                             "Live results appear here as checks complete.");

        HostColumn.Header = T("میزبان", "HOST");
        PortColumn.Header = T("پورت", "PORT");
        StatusColumn.Header = T("وضعیت", "STATUS");
        LatencyColumn.Header = T("تأخیر", "LATENCY");
        ServiceColumn.Header = T("سرویس", "SERVICE");
        CheckedAtColumn.Header = T("زمان بررسی", "CHECKED AT");

        SetEngineStatus(_engineStatus);

        ResultsGrid.Items.Refresh();
        RefreshMetrics();
        RefreshResultsState();
    }

    // -------------------------------------------------------------- window chrome

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDarkTitleBar();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == System.Windows.Input.Key.Escape && _scanCts is not null)
        {
            Stop_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Enter &&
                 System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control &&
                 _scanCts is null)
        {
            Start_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    // DWM attribute ids /values used to keep the non-client area in sync with the dark theme.
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmWindowCornerRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static int ColorRef(byte r, byte g, byte b) => r | (g << 8) | (b << 16);

    private void ApplyDarkTitleBar()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        var enabled = 1;
        if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));

        var caption = ColorRef(0x0E, 0x17, 0x29);
        var border = ColorRef(0x26, 0x36, 0x50);
        var text = ColorRef(0xF1, 0xF5, 0xFC);
        var round = DwmWindowCornerRound;

        // These attributes only exist on Windows 11; failures on Windows 10 are harmless.
        DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(int));
        DwmSetWindowAttribute(handle, DwmwaTextColor, ref text, sizeof(int));
        DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));
    }
}
