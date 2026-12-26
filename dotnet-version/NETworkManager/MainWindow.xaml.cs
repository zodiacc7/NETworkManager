using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using NETworkManager.Models;
using NETworkManager.Services;

namespace NETworkManager;

public partial class MainWindow : Window
{
    public ObservableCollection<ScanResult> Results { get; } = new();
    private readonly ScanEngine _engine = new();
    private CancellationTokenSource? _scanCts;
    private DateTime _scanStarted;
    private int _checked, _open;
    private bool _isPersian;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        ApplyLanguage();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null) return;
        var hosts = TargetsBox.Text.Split(new[] { ',', ';', '\\r', '\\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        var ports = new List<int>();
        foreach (var part in PortsBox.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                MessageBox.Show(_isPersian ? "فهرست پورت‌ها معتبر نیست." : "The port list contains an invalid port (1–65535).", "NETworkManager", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ports.Add(port);
        }
        if (hosts.Length == 0 || ports.Count == 0)
        {
            MessageBox.Show(_isPersian ? "حداقل یک میزبان و یک پورت وارد کنید." : "Enter at least one host and one port.");
            return;
        }

        Results.Clear(); _checked = 0; _open = 0; _scanStarted = DateTime.Now;
        MetricTargets.Text = hosts.Length.ToString(); MetricChecked.Text = "0"; MetricOpen.Text = "0"; MetricElapsed.Text = "00:00";
        _scanCts = new CancellationTokenSource();
        StartButton.IsEnabled = false; StopButton.IsEnabled = true; EngineState.Text = _isPersian ? "در حال اسکن" : "Scanning";
        var concurrency = int.TryParse((ConcurrencyBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString(), out var c) ? c : 128;
        try
        {
            await _engine.RunAsync(hosts, ports, concurrency, 2500, async result =>
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    Results.Add(result); _checked++; if (result.Status == "Open") _open++;
                    MetricChecked.Text = _checked.ToString(); MetricOpen.Text = _open.ToString();
                    MetricElapsed.Text = (DateTime.Now - _scanStarted).ToString(@"mm:ss");
                    ResultsCount.Text = $"{Results.Count} {(_isPersian ? "نتیجه" : "results")}";
                }).Task;
            }, _scanCts.Token);
            EngineState.Text = _isPersian ? "تکمیل شد" : "Completed";
        }
        catch (OperationCanceledException) { EngineState.Text = _isPersian ? "متوقف شد" : "Stopped"; }
        catch (Exception ex) { EngineState.Text = _isPersian ? "خطا" : "Error"; MessageBox.Show(ex.Message, "Scan error"); }
        finally
        {
            _scanCts.Dispose(); _scanCts = null;
            StartButton.IsEnabled = true; StopButton.IsEnabled = false;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Results.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = "networkmanager-results.csv" };
        if (dialog.ShowDialog() != true) return;
        var sb = new StringBuilder("Host,Port,Status,LatencyMs,Service,CheckedAt\r\n");
        foreach (var r in Results)
            sb.AppendLine($"{Csv(r.Host)},{r.Port},{r.Status},{r.LatencyMs.ToString(CultureInfo.InvariantCulture)},{Csv(r.Service)},{r.CheckedAt:O}");
        File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private void LanguageButton_Click(object sender, RoutedEventArgs e) { _isPersian = !_isPersian; ApplyLanguage(); }

    private void ApplyLanguage()
    {
        FlowDirection = _isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        LanguageButton.Content = _isPersian ? "English" : "فارسی";
        PageTitle.Text = _isPersian ? "اسکنر پراکسی" : "Proxy Scanner";
        PageSubtitle.Text = _isPersian ? "بررسی سرویس‌های در دسترس در میزبان‌های مجاز شما." : "Discover reachable services across your authorized targets.";
        MetricTargetsLabel.Text = _isPersian ? "میزبان‌ها" : "TARGETS";
        MetricCheckedLabel.Text = _isPersian ? "بررسی‌شده" : "CHECKED";
        MetricOpenLabel.Text = _isPersian ? "پورت‌های باز" : "OPEN PORTS";
        MetricElapsedLabel.Text = _isPersian ? "زمان سپری‌شده" : "ELAPSED";
        TargetsLabel.Text = _isPersian ? "میزبان‌ها / IPها" : "TARGET HOSTS / IPs";
        PortsLabel.Text = _isPersian ? "پورت‌ها" : "PORTS";
        ConcurrencyLabel.Text = _isPersian ? "هم‌زمانی" : "CONCURRENCY";
        StartButton.Content = _isPersian ? "▶  شروع اسکن" : "▶  Start Scan";
        StopButton.Content = _isPersian ? "■  توقف" : "■  Stop";
        ResultsTitle.Text = _isPersian ? "نتایج اسکن" : "Scan Results";
        ResultsHint.Text = _isPersian ? "نتایج هم‌زمان با پایان هر بررسی نمایش داده می‌شوند." : "Live results appear here as checks complete.";
        ResultsCount.Text = $"{Results.Count} {(_isPersian ? "نتیجه" : "results")}";
        EngineState.Text = _scanCts is null ? (_isPersian ? "آماده" : "Ready") : (_isPersian ? "در حال اسکن" : "Scanning");
    }
}
