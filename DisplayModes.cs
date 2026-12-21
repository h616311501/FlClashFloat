using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace FlClashFloat;

public partial class MainWindow
{
    record DisplayOptions(bool Compact = false, bool PassThrough = false);
    static string DisplayFile => Path.Combine(Path.GetDirectoryName(Position)!, "display.json");
    DisplayOptions display = new();
    const int CompactKey = 501, PassKey = 502;
    const int ExStyle = -20, Transparent = 0x20, NoActivate = 0x08000000;
    const int WmHotkey = 0x0312;
    const uint CtrlAltNoRepeat = 0x4003;
    IntPtr handle;
    HwndSource? source;
    Forms.NotifyIcon? tray;
    Forms.ToolStripMenuItem? compactItem, passItem;
    bool compactKeyReady, passKeyReady;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowStyle(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowStyle(IntPtr window, int index, int value);
    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    void InitDisplay()
    {
        handle = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(DisplayMessage);
        compactKeyReady = RegisterHotKey(handle, CompactKey, CtrlAltNoRepeat, (uint)Forms.Keys.F9);
        passKeyReady = RegisterHotKey(handle, PassKey, CtrlAltNoRepeat, (uint)Forms.Keys.F10);
        CompactMenu.InputGestureText = compactKeyReady ? "Ctrl+Alt+F9" : "";
        PassMenu.InputGestureText = passKeyReady ? "Ctrl+Alt+F10" : "";
        PassButton.ToolTip = "移除背景，点击穿过整个窗口。单击托盘下载箭头恢复完整模式。";
        CompactButton.ToolTip = "只显示下载速度，双击胶囊恢复完整模式。";

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("恢复完整小窗", null, (_, _) => RestoreFull());
        menu.Items.Add(new Forms.ToolStripSeparator());
        compactItem = new Forms.ToolStripMenuItem("精简模式 · 仅下载", null, (_, _) => ToggleCompact(this, new()))
            { ShortcutKeyDisplayString = CompactMenu.InputGestureText };
        passItem = new Forms.ToolStripMenuItem("半透明模式 · 鼠标穿透", null, (_, _) => TogglePass(this, new()))
            { ShortcutKeyDisplayString = PassMenu.InputGestureText };
        menu.Items.Add(compactItem);
        menu.Items.Add(passItem);
        menu.Items.Add("重置位置", null, (_, _) => ResetPosition(this, new()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出悬浮窗", null, (_, _) => Close());
        tray = new Forms.NotifyIcon { Icon = DownloadIcon(), ContextMenuStrip = menu,
            Text = "FlClash 悬浮窗 · 单击恢复完整模式", Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreFull(); };
        try
        {
            if (File.Exists(DisplayFile))
                display = JsonSerializer.Deserialize<DisplayOptions>(File.ReadAllBytes(DisplayFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        ApplyDisplay(display, false);
    }

    static Drawing.Icon DownloadIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using var graphics = Drawing.Graphics.FromImage(bmp);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var disk = new Drawing.SolidBrush(Drawing.Color.FromArgb(18, 49, 61));
        using var mint = new Drawing.Pen(Drawing.Color.FromArgb(98, 255, 210), 3.5f)
            { StartCap = Drawing.Drawing2D.LineCap.Round, EndCap = Drawing.Drawing2D.LineCap.Round,
              LineJoin = Drawing.Drawing2D.LineJoin.Round };
        graphics.FillEllipse(disk, 0, 0, 31, 31);
        graphics.DrawLine(mint, 16, 7, 16, 23);
        graphics.DrawLines(mint, new Drawing.Point[] { new(9, 16), new(16, 23), new(23, 16) });
        IntPtr icon = bmp.GetHicon();
        try { return (Drawing.Icon)Drawing.Icon.FromHandle(icon).Clone(); }
        finally { DestroyIcon(icon); }
    }

    IntPtr DisplayMessage(IntPtr hwnd, int message, IntPtr key, IntPtr data, ref bool handled)
    {
        if (message != WmHotkey || !IsEnabled) return IntPtr.Zero;
        if (key == CompactKey) ToggleCompact(this, new());
        else if (key == PassKey) TogglePass(this, new());
        else return IntPtr.Zero;
        handled = true;
        return IntPtr.Zero;
    }

    void ToggleCompact(object sender, RoutedEventArgs e) =>
        ApplyDisplay(display with { Compact = !display.Compact });

    void TogglePass(object sender, RoutedEventArgs e) =>
        ApplyDisplay(display with { PassThrough = !display.PassThrough });

    void RestoreFull()
    {
        ApplyDisplay(new());
        Activate();
    }

    void DragPill(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2) RestoreFull();
        else MoveBar(sender, e);
    }

    void ApplyDisplay(DisplayOptions next, bool save = true)
    {
        if (!IsEnabled || tray == null) return;
        FrameRoot.ContextMenu.IsOpen = false;
        Groups.IsDropDownOpen = false;
        if (Panel.IsVisible) TogglePanel(this, new());
        var area = WorkArea();
        double right = Left + Width, bottom = Top + ActualHeight;
        bool keepRight = right - area.Left > area.Right - Left;
        bool keepBottom = bottom - area.Top > area.Bottom - Top;

        // Layered-window pass-through applies even to opaque text pixels, across processes.
        const int flags = Transparent | NoActivate;
        int style = GetWindowStyle(handle, ExStyle);
        SetWindowStyle(handle, ExStyle, next.PassThrough ? style | flags : style & ~flags);
        bool pass = (GetWindowStyle(handle, ExStyle) & Transparent) != 0;
        bool compact = next.Compact;
        bool justEnabled = pass && !display.PassThrough;
        display = new(compact, pass);
        CompactMenu.IsChecked = compactItem!.Checked = compact;
        PassMenu.IsChecked = passItem!.Checked = pass;
        Width = compact ? 108 : 282;
        FrameRoot.IsHitTestVisible = !pass;
        FrameRoot.Padding = new Thickness(compact ? 0 : 6);
        FrameRoot.CornerRadius = new CornerRadius(compact ? 17 : 16);
        FrameRoot.Background = pass ? Brushes.Transparent : (Brush)FindResource(compact ? "PillSurface" : "Surface");
        FrameRoot.BorderBrush = pass ? Brushes.Transparent : new SolidColorBrush(
            compact ? Color.FromRgb(75, 132, 130) : Color.FromRgb(83, 101, 121));
        FrameRoot.Effect = pass ? (Effect)FindResource("Ink") : null;
        Bar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Pill.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Grip.Visibility = Divider.Visibility = pass ? Visibility.Hidden : Visibility.Visible;
        Toggle.Background = pass ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(148, 14, 23, 34));
        Toggle.Focusable = !pass;
        if (pass) Keyboard.ClearFocus();
        UpdateLayout();
        if (!save) return;
        if (keepRight) Left = right - Width;
        if (keepBottom) Top = bottom - ActualHeight;
        Clamp();
        SavePosition();
        try { File.WriteAllBytes(DisplayFile, JsonSerializer.SerializeToUtf8Bytes(display)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (justEnabled)
            tray.ShowBalloonTip(3000, "已开启鼠标穿透",
                "单击托盘下载箭头恢复完整小窗。" + (passKeyReady ? "Ctrl+Alt+F10 可关闭穿透。" : ""),
                Forms.ToolTipIcon.Info);
    }

    void DisposeDisplay()
    {
        if (compactKeyReady) UnregisterHotKey(handle, CompactKey);
        if (passKeyReady) UnregisterHotKey(handle, PassKey);
        if (source is { IsDisposed: false }) source.RemoveHook(DisplayMessage);
        if (tray == null) return;
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Icon?.Dispose();
        tray.Dispose();
    }
}
