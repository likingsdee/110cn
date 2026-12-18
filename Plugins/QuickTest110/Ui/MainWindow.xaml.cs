using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace QuickTestUi110;

public partial class MainWindow : Window
{
    private const string DefaultClientDir = @"C:\Games\110CN\110CN";
    private const string DllFileName = "DNF110QuickTest.dll";
    private const string LoaderFileName = "QuickTestLoader110.exe";

    private readonly IpcClient _ipc = new();
    private readonly DispatcherTimer _stateTimer;
    private readonly DispatcherTimer _procTimer;
    private readonly string _configPath;

    private string _dllPath = "";
    private string _loaderPath = "";
    private bool _loading;
    private bool _suppressToggleEvents;
    private uint _tailPid;
    private long _tailOffset;
    private string _tailFilePath = "";

    public MainWindow()
    {
        InitializeComponent();
        _configPath = Path.Combine(AppContext.BaseDirectory, "ui-config.txt");
        ClientDirBox.Text = LoadSavedClientDir();
        ResolveBinaries();

        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _stateTimer.Tick += (_, _) => TickStateAndLogs();

        _procTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _procTimer.Tick += (_, _) => RefreshProcesses(silent: true);

        Loaded += (_, _) =>
        {
            AppendLog("DNF 110CN 测试助手已启动。");
            if (string.IsNullOrEmpty(_dllPath) || string.IsNullOrEmpty(_loaderPath))
                AppendLog("[警告] 未找到插件 DLL 或加载器，请先运行 BUILD.ps1 构建。");
            else
                AppendLog($"已就绪：DLL={_dllPath}");
            RefreshProcesses(silent: false);
            _stateTimer.Start();
            _procTimer.Start();
        };

        Closed += (_, _) =>
        {
            _stateTimer.Stop();
            _procTimer.Stop();
            _ipc.Dispose();
            SaveClientDir(ClientDirBox.Text.Trim());
        };
    }

    private string LoadSavedClientDir()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string saved = File.ReadAllText(_configPath, Encoding.UTF8).Trim();
                if (!string.IsNullOrEmpty(saved) && Path.IsPathFullyQualified(saved))
                    return saved;
            }
        }
        catch { }
        return DefaultClientDir;
    }

    private void SaveClientDir(string dir)
    {
        try
        {
            if (!string.IsNullOrEmpty(dir) && Path.IsPathFullyQualified(dir))
                File.WriteAllText(_configPath, dir, new UTF8Encoding(false));
        }
        catch { }
    }

    private void ResolveBinaries()
    {
        string baseDir = AppContext.BaseDirectory;
        string localDll = Path.Combine(baseDir, DllFileName);
        string localLoader = Path.Combine(baseDir, LoaderFileName);
        if (File.Exists(localDll) && File.Exists(localLoader))
        {
            _dllPath = Path.GetFullPath(localDll);
            _loaderPath = Path.GetFullPath(localLoader);
            return;
        }

        // Fallback: ../Work/latest-verified.txt
        string latestFile = Path.GetFullPath(Path.Combine(baseDir, "..", "Work", "latest-verified.txt"));
        if (File.Exists(latestFile))
        {
            string runDir = File.ReadAllText(latestFile, Encoding.UTF8).Trim();
            string dll = Path.Combine(runDir, DllFileName);
            string loader = Path.Combine(runDir, "Loader", LoaderFileName);
            if (File.Exists(dll) && File.Exists(loader))
            {
                _dllPath = Path.GetFullPath(dll);
                _loaderPath = Path.GetFullPath(loader);
            }
        }
    }

    private void RefreshProcesses(bool silent)
    {
        if (_loading) return;
        string clientDir = ClientDirBox.Text.Trim();
        if (string.IsNullOrEmpty(clientDir) || !Path.IsPathFullyQualified(clientDir)) return;

        uint prevSelectedPid = (ProcessCombo.SelectedItem as GameProcessInfo)?.Pid ?? 0;
        List<GameProcessInfo> procs = ProcessScanner.FindGameProcesses(clientDir);

        ProcessCombo.ItemsSource = procs;
        if (procs.Count == 0)
        {
            ProcessCombo.SelectedItem = null;
            _ipc.Detach();
            UpdateUiDisconnected("未发现游戏", "请先启动 110CN 游戏客户端", hasGame: false);
            if (!silent) AppendLog("未检测到运行中的 110CN DNF.exe 进程。");
            return;
        }

        GameProcessInfo selected = procs.FirstOrDefault(p => p.Pid == prevSelectedPid)
            ?? procs.FirstOrDefault(p => p.Connected)
            ?? procs[0];
        ProcessCombo.SelectedItem = selected;
        SyncSelection(selected, silent);
    }

    private void SyncSelection(GameProcessInfo? proc, bool silent)
    {
        if (proc is null)
        {
            _ipc.Detach();
            UpdateUiDisconnected("未发现游戏", "请先启动 110CN 游戏客户端", hasGame: false);
            return;
        }

        if (_ipc.TryAttach(proc.Pid))
        {
            StartTailForPid(proc.Pid);
            if (!silent) AppendLog($"已连接到游戏进程 PID={proc.Pid}。");
            TickStateAndLogs();
        }
        else
        {
            _ipc.Detach();
            UpdateUiDisconnected("待加载", $"已发现 PID {proc.Pid}，点击「一键加载插件」即可生效", hasGame: true);
        }
    }

    private void StartTailForPid(uint pid)
    {
        if (_tailPid == pid && !string.IsNullOrEmpty(_tailFilePath)) return;
        _tailPid = pid;
        _tailOffset = 0;
        string dir = string.IsNullOrEmpty(_dllPath) ? AppContext.BaseDirectory : Path.GetDirectoryName(_dllPath)!;
        _tailFilePath = Path.Combine(dir, $"quicktest110-{pid}.log");
    }

    private void TickStateAndLogs()
    {
        if (_ipc.Pid == 0)
        {
            if (ProcessCombo.SelectedItem is GameProcessInfo p && IpcClient.ProbeConnected(p.Pid))
                SyncSelection(p, silent: true);
            return;
        }

        Qt110State st = _ipc.ReadState();
        if (!st.Connected || !st.Installed)
        {
            _ipc.Detach();
            UpdateUiDisconnected("待加载", "未检测到插件连接（如游戏已退出请刷新）", hasGame: ProcessCombo.SelectedItem is not null);
            return;
        }

        string modeText = st.SceneMode switch
        {
            1 => "城镇",
            3 => "副本",
            _ => $"场景 {st.SceneMode}"
        };
        StatusText.Text = $"已连接 · {modeText}";
        StatusText.Foreground = Brushes.White;
        StatusDot.Fill = (Brush)FindResource("AccentGreen");
        StatusBadge.Background = new SolidColorBrush(Color.FromRgb(16, 66, 52));
        SceneDetailText.Text = $"PID {st.Pid} | {modeText} | 角色实体：{(st.PlayerReady ? "已就绪" : "等待进图")}";

        LoadBtn.IsEnabled = false;
        LoadBtn.Content = "已加载";
        SetFeatureControlsEnabled(true);

        _suppressToggleEvents = true;
        DmgToggle.IsChecked = st.Dmg100;
        KillToggle.IsChecked = st.Kill;
        GodToggle.IsChecked = st.God;
        SpeedToggle.IsChecked = st.Speed;
        _suppressToggleEvents = false;

        ReadNewNativeLogLines();
    }

    private void UpdateUiDisconnected(string badge, string detail, bool hasGame)
    {
        StatusText.Text = badge;
        StatusText.Foreground = (Brush)FindResource("TextSecondary");
        StatusDot.Fill = hasGame ? (Brush)FindResource("AccentAmber") : new SolidColorBrush(Color.FromRgb(100, 116, 139));
        StatusBadge.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        SceneDetailText.Text = detail;

        LoadBtn.IsEnabled = hasGame && !_loading && !string.IsNullOrEmpty(_dllPath) && !string.IsNullOrEmpty(_loaderPath);
        LoadBtn.Content = _loading ? "加载中..." : "一键加载插件";
        SetFeatureControlsEnabled(false);

        _suppressToggleEvents = true;
        DmgToggle.IsChecked = false;
        KillToggle.IsChecked = false;
        GodToggle.IsChecked = false;
        SpeedToggle.IsChecked = false;
        _suppressToggleEvents = false;
    }

    private void SetFeatureControlsEnabled(bool enabled)
    {
        DmgToggle.IsEnabled = enabled;
        KillToggle.IsEnabled = enabled;
        GodToggle.IsEnabled = enabled;
        SpeedToggle.IsEnabled = enabled;
        OnceBtn.IsEnabled = enabled;
        ResetAllBtn.IsEnabled = enabled;
    }

    private void ReadNewNativeLogLines()
    {
        if (string.IsNullOrEmpty(_tailFilePath) || !File.Exists(_tailFilePath)) return;
        try
        {
            using var fs = new FileStream(_tailFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _tailOffset) _tailOffset = 0;
            if (fs.Length == _tailOffset) return;
            fs.Position = _tailOffset;
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            string chunk = sr.ReadToEnd();
            _tailOffset = fs.Position;
            if (!string.IsNullOrEmpty(chunk))
            {
                foreach (string raw in chunk.Split('\n'))
                {
                    string line = raw.TrimEnd('\r').TrimStart('\uFEFF');
                    if (!string.IsNullOrWhiteSpace(line)) AppendLog(line, addTimestamp: false);
                }
            }
        }
        catch { }
    }

    private async void LoadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ProcessCombo.SelectedItem is not GameProcessInfo target)
        {
            AppendLog("[提示] 请先启动游戏并点击「刷新」选择进程。");
            return;
        }
        string clientDir = ClientDirBox.Text.Trim();
        if (!Directory.Exists(clientDir))
        {
            AppendLog($"[错误] 客户端目录不存在：{clientDir}");
            return;
        }
        SaveClientDir(clientDir);
        ResolveBinaries();
        if (string.IsNullOrEmpty(_dllPath) || string.IsNullOrEmpty(_loaderPath))
        {
            AppendLog("[错误] 未找到 DNF110QuickTest.dll 或 QuickTestLoader110.exe。");
            return;
        }

        _loading = true;
        LoadBtn.IsEnabled = false;
        LoadBtn.Content = "加载中...";
        AppendLog($"正在安全加载到 PID={target.Pid} ...");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _loaderPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--client-dir");
            psi.ArgumentList.Add(clientDir);
            psi.ArgumentList.Add("--dll");
            psi.ArgumentList.Add(_dllPath);
            psi.ArgumentList.Add("--pid");
            psi.ArgumentList.Add(target.Pid.ToString());
            psi.ArgumentList.Add("--created-filetime");
            psi.ArgumentList.Add(target.CreatedFileTime.ToString());
            psi.ArgumentList.Add("--in-place");
            psi.ArgumentList.Add("--no-follow");

            int exitCode = await Task.Run(() =>
            {
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动加载器进程。");
                p.OutputDataReceived += (_, args) =>
                {
                    if (!string.IsNullOrWhiteSpace(args.Data))
                        Dispatcher.BeginInvoke(() => AppendLog(args.Data));
                };
                p.ErrorDataReceived += (_, args) =>
                {
                    if (!string.IsNullOrWhiteSpace(args.Data))
                        Dispatcher.BeginInvoke(() => AppendLog(args.Data));
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit(30000);
                return p.HasExited ? p.ExitCode : -1;
            });

            if (exitCode == 0)
            {
                AppendLog($"加载成功！正在连接 PID={target.Pid} 控制通道...");
                _tailPid = 0;
                _tailOffset = 0;
                RefreshProcesses(silent: true);
            }
            else
            {
                AppendLog($"[失败] 加载器退出码={exitCode}（若已加载过旧版请重启游戏后再试）。");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[异常] 加载过程出错：{ex.Message}");
        }
        finally
        {
            _loading = false;
            RefreshProcesses(silent: true);
        }
    }

    private void SendToggle(Qt110CommandOp op, bool isOn)
    {
        if (_suppressToggleEvents) return;
        if (!_ipc.SendCommand(op, isOn ? 1 : 0))
            AppendLog("[警告] 控制通道已断开，请检查游戏进程状态。");
    }

    private void DmgToggle_Click(object sender, RoutedEventArgs e) => SendToggle(Qt110CommandOp.SetDmg100, DmgToggle.IsChecked == true);
    private void KillToggle_Click(object sender, RoutedEventArgs e) => SendToggle(Qt110CommandOp.SetKill, KillToggle.IsChecked == true);
    private void GodToggle_Click(object sender, RoutedEventArgs e) => SendToggle(Qt110CommandOp.SetGod, GodToggle.IsChecked == true);
    private void SpeedToggle_Click(object sender, RoutedEventArgs e) => SendToggle(Qt110CommandOp.SetSpeed, SpeedToggle.IsChecked == true);

    private void OnceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_ipc.SendCommand(Qt110CommandOp.TriggerOnce, 1))
            AppendLog("[警告] 控制通道已断开，无法触发单次点杀。");
    }

    private async void ResetAllBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (Qt110CommandOp op in new[] { Qt110CommandOp.SetKill, Qt110CommandOp.SetGod, Qt110CommandOp.SetDmg100, Qt110CommandOp.SetSpeed })
        {
            _ipc.SendCommand(op, 0);
            await Task.Delay(35);
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshProcesses(silent: false);

    private void ProcessCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && ProcessCombo.SelectedItem is GameProcessInfo p)
            SyncSelection(p, silent: true);
    }

    private void BrowseDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择 110CN 游戏客户端目录（包含 DNF.exe）",
            InitialDirectory = Directory.Exists(ClientDirBox.Text) ? ClientDirBox.Text : DefaultClientDir
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrEmpty(dlg.FolderName))
        {
            ClientDirBox.Text = dlg.FolderName;
            SaveClientDir(dlg.FolderName);
            RefreshProcesses(silent: false);
        }
    }

    private void TopMostCheck_Changed(object sender, RoutedEventArgs e) => Topmost = TopMostCheck.IsChecked == true;

    private void ClearLogBtn_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void OpenLogDirBtn_Click(object sender, RoutedEventArgs e)
    {
        string dir = string.IsNullOrEmpty(_dllPath) ? AppContext.BaseDirectory : Path.GetDirectoryName(_dllPath)!;
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void AppendLog(string message, bool addTimestamp = true)
    {
        string text = addTimestamp ? $"[{DateTime.Now:HH:mm:ss}] {message}" : message;
        if (LogBox.Text.Length > 32000)
            LogBox.Text = LogBox.Text[^16000..];
        LogBox.AppendText(text + Environment.NewLine);
        LogBox.ScrollToEnd();
    }
}
