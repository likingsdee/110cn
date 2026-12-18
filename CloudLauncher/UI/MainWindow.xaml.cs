using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DNF100.CloudLauncher;

public partial class MainWindow : Window
{
    private readonly ILauncherBackend backend;
    private readonly RememberedCredentialStore credentials = new();
    private LauncherSettings settings;
    private bool busy;
    private CancellationTokenSource? operationCancellation;

    public MainWindow(ILauncherBackend backend)
    {
        this.backend = backend;
        settings = backend.Settings;
        InitializeComponent();
        UpdateDays.ItemsSource = PlayerUpdateLog.Load();
        LauncherVersionText.Text = "v" + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        AccountInput.Text = settings.RememberAccount ? settings.Account : "";
        RememberCheck.IsChecked = settings.RememberAccount;
        RestoreRememberedPassword();
        RefreshSettingsDisplay();
        Closing += Window_Closing;
        Loaded += async (_, _) =>
        {
            await RunUpdateAsync();
        };
    }

    private void RefreshSettingsDisplay()
    {
        ServerText.Text = Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var server)
            ? server.Authority : settings.ServerUrl;
        ServerText.ToolTip = settings.ServerUrl;
        ClientPathText.Text = string.IsNullOrWhiteSpace(settings.ClientDirectory)
            ? "请选择 DNF.exe 所在目录" : settings.ClientDirectory;
        ClientPathText.ToolTip = settings.ClientDirectory;
    }

    private void SaveCurrentSettings()
    {
        bool remember = RememberCheck.IsChecked == true;
        settings = settings with { Account = remember ? AccountInput.Text.Trim() : "", RememberAccount = remember };
        backend.SaveSettings(settings);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        StartButton.IsEnabled = !value;
        RegisterButton.IsEnabled = !value;
        CheckButton.IsEnabled = !value;
        SettingsButton.IsEnabled = !value;
        BrowseButton.IsEnabled = !value;
        UpdateButton.IsEnabled = !value;
        AccountInput.IsEnabled = !value;
        PasswordInput.IsEnabled = !value;
        RememberCheck.IsEnabled = !value;
        RememberPasswordCheck.IsEnabled = !value;
        ProgressBar.IsIndeterminate = value;
        ProgressBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        if (!value) CancelUpdateButton.Visibility = Visibility.Collapsed;
    }

    private async Task RunOperationAsync(Func<Task<string>> action)
    {
        if (busy)
            return;
        SetBusy(true);
        using var cancellation = new CancellationTokenSource();
        operationCancellation = cancellation;
        StatusText.Foreground = (Brush)FindResource("MutedBrush");
        bool restart = false;
        try
        {
            SaveCurrentSettings();
            StatusText.Text = await action();
            StatusText.Foreground = (Brush)FindResource("TextBrush");
        }
        catch (LauncherRestartRequiredException error)
        {
            StatusText.Text = error.Message;
            restart = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = cancellation.IsCancellationRequested ? "更新已取消，原文件已保留" : "更新或连接超时，请检查网络后重试";
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 174, 127));
        }
        finally
        {
            operationCancellation = null;
            SetBusy(false);
        }
        if (restart) Application.Current.Shutdown();
    }

    private bool ValidateCredentials()
    {
        if (string.IsNullOrWhiteSpace(AccountInput.Text))
        {
            StatusText.Text = "请输入账号";
            AccountInput.Focus();
            return false;
        }
        if (string.IsNullOrEmpty(PasswordInput.Password))
        {
            StatusText.Text = "请输入密码";
            PasswordInput.Focus();
            return false;
        }
        return true;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (busy || !ValidateCredentials())
            return;
        if (string.IsNullOrWhiteSpace(settings.ClientDirectory))
        {
            BrowseButton_Click(sender, e);
            if (string.IsNullOrWhiteSpace(settings.ClientDirectory))
                return;
        }
        string account = AccountInput.Text.Trim();
        string password = PasswordInput.Password;
        string origin = settings.ServerUrl;
        bool rememberPassword = RememberPasswordCheck.IsChecked == true;
        bool credentialSaveFailed = false;
        var progress = new Progress<string>(message =>
        {
            StatusText.Text = message;
            CancelUpdateButton.Visibility = Visibility.Collapsed;
            ProgressBar.IsIndeterminate = true;
        });
        await RunOperationAsync(async () =>
        {
            string result = await backend.StartAsync(account, password, progress, UpdateProgress(), operationCancellation!.Token,
                authenticated: rememberPassword ? () =>
                {
                    try { credentials.SaveAuthenticated(origin, account, password); }
                    catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                        or System.Security.Cryptography.CryptographicException)
                    { credentialSaveFailed = true; }
                } : null);
            return credentialSaveFailed ? result + " 本机密码未能保存，下次请重新输入。" : result;
        });
    }

    private void RestoreRememberedPassword()
    {
        if (PasswordInput is null || RememberPasswordCheck is null || RememberCheck is null) return;
        string? saved = RememberCheck.IsChecked == true ? credentials.TryRead(settings.ServerUrl, AccountInput.Text.Trim()) : null;
        PasswordInput.Password = saved ?? "";
        RememberPasswordCheck.IsChecked = saved is not null;
    }

    private void AccountInput_TextChanged(object sender, TextChangedEventArgs e) => RestoreRememberedPassword();

    private void RememberPassword_Click(object sender, RoutedEventArgs e)
    {
        if (RememberPasswordCheck.IsChecked == true) { RememberCheck.IsChecked = true; return; }
        try { credentials.Clear(); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            RememberPasswordCheck.IsChecked = true;
            StatusText.Text = "无法清除本机已保存的密码，请检查本机文件权限后重试。";
        }
    }

    private void RememberAccount_Click(object sender, RoutedEventArgs e)
    {
        if (RememberCheck.IsChecked == true) return;
        RememberPasswordCheck.IsChecked = false;
        try { credentials.Clear(); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            RememberCheck.IsChecked = true;
            RememberPasswordCheck.IsChecked = true;
            StatusText.Text = "无法清除本机已保存的密码，请检查本机文件权限后重试。";
        }
    }

    private IProgress<UpdateProgress> UpdateProgress() => new Progress<UpdateProgress>(value =>
    {
        StatusText.Text = value.Message;
        ProgressBar.IsIndeterminate = value.Percent is null;
        if (value.Percent is double percent) ProgressBar.Value = percent;
        CancelUpdateButton.Visibility = value.CanCancel ? Visibility.Visible : Visibility.Collapsed;
        CancelUpdateButton.IsEnabled = operationCancellation?.IsCancellationRequested == false;
    });

    private Task RunUpdateAsync() => RunOperationAsync(() => backend.UpdateAsync(UpdateProgress(), operationCancellation!.Token));

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await RunUpdateAsync();
    }

    private void CancelUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        operationCancellation?.Cancel();
        CancelUpdateButton.IsEnabled = false;
    }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (busy || !ValidateCredentials())
            return;
        string account = AccountInput.Text.Trim();
        string password = PasswordInput.Password;
        StatusText.Text = "正在注册账号…";
        await RunOperationAsync(() => backend.RegisterAsync(account, password));
    }

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "正在连接服务器…";
        await RunOperationAsync(async () =>
        {
            try
            {
                string result = await backend.CheckServerAsync();
                ServerIndicator.Fill = new SolidColorBrush(Color.FromRgb(144, 203, 151));
                return result;
            }
            catch
            {
                ServerIndicator.Fill = new SolidColorBrush(Color.FromRgb(214, 126, 99));
                throw;
            }
        });
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择完整客户端中的 DNF.exe",
            Filter = "DNF 客户端 (DNF.exe)|DNF.exe",
            CheckFileExists = true,
            FileName = "DNF.exe"
        };
        if (System.IO.Directory.Exists(settings.ClientDirectory))
            picker.InitialDirectory = settings.ClientDirectory;
        if (picker.ShowDialog(this) != true)
            return;
        settings = settings with { ClientDirectory = System.IO.Path.GetDirectoryName(picker.FileName)! };
        SaveCurrentSettings();
        RefreshSettingsDisplay();
        StatusText.Text = "游戏目录已保存";
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var serverInput = new TextBox { Text = settings.ServerUrl, Margin = new Thickness(0, 9, 0, 18) };
        var certificateInput = new TextBox { Text = settings.CertificateSha256, Margin = new Thickness(0, 9, 0, 7), MaxLength = 95 };
        var saveButton = new Button
        {
            Content = "保存设置",
            Style = (Style)FindResource("PrimaryButton"),
            Height = 42,
            FontSize = 14,
            IsDefault = true
        };
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "服务器地址", FontSize = 14 });
        panel.Children.Add(serverInput);
        panel.Children.Add(new TextBlock { Text = "证书 SHA-256 指纹", FontSize = 14 });
        panel.Children.Add(certificateInput);
        panel.Children.Add(new TextBlock
        {
            Text = "自签名证书填写管理员提供的 SHA-256 指纹",
            Foreground = (Brush)FindResource("MutedBrush"),
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 20)
        });
        panel.Children.Add(saveButton);
        var dialog = new Window
        {
            Title = "登录器设置",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 440,
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 34)),
            Foreground = (Brush)FindResource("TextBrush"),
            FontFamily = FontFamily,
            Content = panel
        };
        saveButton.Click += (_, _) =>
        {
            if (!Uri.TryCreate(serverInput.Text.Trim(), UriKind.Absolute, out var address)
                || address.Scheme != Uri.UriSchemeHttps)
            {
                MessageBox.Show(dialog, "请输入完整的服务器 HTTPS 地址", "服务器地址", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var candidate = settings with
            {
                ServerUrl = serverInput.Text.Trim().TrimEnd('/'),
                CertificateSha256 = certificateInput.Text.Trim()
            };
            try
            {
                backend.SaveSettings(candidate);
                settings = candidate;
                RestoreRememberedPassword();
                RefreshSettingsDisplay();
                ServerIndicator.Fill = new SolidColorBrush(Color.FromRgb(161, 155, 142));
                StatusText.Text = "服务器设置已保存";
                dialog.Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(dialog, error.Message, "保存设置", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        dialog.ShowDialog();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !busy)
        {
            StartButton_Click(sender, e);
            e.Handled = true;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.OriginalSource is not Button)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            StatusText.Text = "正在处理当前操作，请稍候再关闭";
            return;
        }
        try
        {
            SaveCurrentSettings();
        }
        catch (Exception error)
        {
            e.Cancel = true;
            StatusText.Text = error.Message;
        }
    }
}
