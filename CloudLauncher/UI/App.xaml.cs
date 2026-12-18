using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DNF100.CloudLauncher;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int screenshotIndex = Array.IndexOf(e.Args, "--screenshot");
        bool preview = screenshotIndex >= 0;
        if (preview && screenshotIndex + 1 >= e.Args.Length)
        {
            Shutdown(2);
            return;
        }

        try
        {
            if (await LauncherUpdateHandoff.TryRunHelperAsync(e.Args))
            {
                Shutdown(Environment.ExitCode);
                return;
            }
            var window = new MainWindow(preview ? new PreviewBackend() : BackendFactory.Create());
            if (LauncherUpdateHandoff.TryReadCompletion(e.Args, out string message))
                window.Title = "DNF100 登录器 · " + message;
            MainWindow = window;
            if (preview)
            {
                string outputPath = Path.GetFullPath(e.Args[screenshotIndex + 1]);
                window.AccountInput.Text = "Sample100_账号";
                window.PasswordInput.Password = "PreviewOnly123";
                window.ShowInTaskbar = false;
                window.Loaded += async (_, _) =>
                {
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight,
                        96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                    using (var output = File.Create(outputPath))
                        encoder.Save(output);
                    window.Close();
                };
            }
            window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "DNF100 登录器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private sealed class PreviewBackend : ILauncherBackend
    {
        public LauncherSettings Settings { get; private set; } =
            new("https://103.236.92.250:7443", "", "", true);

        public Task<string> CheckServerAsync() => Task.FromResult("预览模式");
        public Task<string> RegisterAsync(string account, string password) => Task.FromResult("预览模式");
        public Task<string> StartAsync(string account, string password, IProgress<string> progress,
            IProgress<UpdateProgress>? updateProgress = null, CancellationToken cancellation = default, Action? authenticated = null) =>
            Task.FromResult("预览模式");
        public Task<string> UpdateAsync(IProgress<UpdateProgress> progress, CancellationToken cancellation) => Task.FromResult("预览模式");
        public void SaveSettings(LauncherSettings settings) => Settings = settings;
    }
}
