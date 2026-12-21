using Microsoft.Win32;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FlClashFloat;

static class ConnectionStore
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlClashFloat", "connection.dat");

    public static Connection Load()
    {
        if (!File.Exists(FilePath)) return new();
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<Connection>(bytes) ?? new(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public static void Save(Connection settings, bool remember)
    {
        if (!remember || (settings.Method == Login.Auto && settings.PreferencesFile.Length == 0))
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings);
        try
        {
            File.WriteAllBytes(FilePath + ".tmp", ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            File.Move(FilePath + ".tmp", FilePath, true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

public partial class ConnectionWindow : Window
{
    readonly CancellationTokenSource closed = new();
    internal Connection Result { get; private set; }

    internal ConnectionWindow(Connection current)
    {
        InitializeComponent();
        Result = current;
        FilePath.Text = current.PreferencesFile.Length == 0 ? Connection.DefaultFile : current.PreferencesFile;
        Method.SelectedIndex = (int)current.Method;
        Port.Text = current.Port.ToString();
        User.Text = current.User;
        Password.Password = current.Password;
        Remember.IsChecked = current.Method != Login.Auto && ConnectionStore.Load().Method == current.Method;
        Closed += (_, _) => { closed.Cancel(); Password.Clear(); };
    }

    void MethodChanged(object sender, SelectionChangedEventArgs e)
    {
        var login = (Login)Method.SelectedIndex;
        Automatic.Visibility = login == Login.Auto ? Visibility.Visible : Visibility.Collapsed;
        Manual.Visibility = login == Login.Auto ? Visibility.Collapsed : Visibility.Visible;
        UserLine.Visibility = login == Login.Basic ? Visibility.Visible : Visibility.Collapsed;
        PasswordLabel.Text = login == Login.Basic ? "接口密码" : "控制密钥";
        Help.Text = login == Login.Basic
            ? "只用于明确要求 Basic 认证的本机控制接口。原版 FlClash 请使用自动读取或密钥。"
            : "填写外部控制器端口和密钥，不是系统代理端口（通常为 7890）。";
        Password.Clear();
        User.Clear();
        Status.Text = "仅连接本机控制器。测试不会切换节点或模式。";
        Status.Foreground = Brushes.LightBlue;
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "FlClash 配置|shared_preferences.json|JSON 文件|*.json" };
        if (picker.ShowDialog(this) == true) FilePath.Text = picker.FileName;
    }

    void ResetFile(object sender, RoutedEventArgs e) => FilePath.Text = Connection.DefaultFile;

    async void TestClick(object sender, RoutedEventArgs e)
    {
        Form.IsEnabled = Test.IsEnabled = Save.IsEnabled = false;
        Status.Foreground = Brushes.LightBlue;
        Status.Text = "正在验证控制器和代理组…";
        try
        {
            var method = (Login)Method.SelectedIndex;
            var next = method == Login.Auto
                ? new Connection { PreferencesFile = FilePath.Text == Connection.DefaultFile ? "" : FilePath.Text }
                : new Connection { Method = method, Port = int.TryParse(Port.Text, out int port) ? port : 0,
                    User = User.Text.Trim(), Password = Password.Password };
            var resolved = next.Resolve();
            using var api = Controller.Connect(resolved);
            var snapshot = await api.Read(closed.Token);
            if (closed.IsCancellationRequested) return;
            Status.Foreground = Brushes.Aquamarine;
            Status.Text = $"已连接 127.0.0.1:{resolved.Port} · {snapshot.Groups.Length} 个手动代理组";
            if (sender != Save) return;
            ConnectionStore.Save(next, method == Login.Auto || Remember.IsChecked == true);
            Result = next;
            DialogResult = true;
        }
        catch (Exception ex) when (!closed.IsCancellationRequested)
        {
            Status.Foreground = Brushes.PeachPuff;
            Status.Text = Controller.Explain(ex) + "。原连接未更改。";
        }
        catch (Exception) when (closed.IsCancellationRequested) { }
        finally { Form.IsEnabled = Test.IsEnabled = Save.IsEnabled = true; }
    }
}
