using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.Core.Input;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// A few lines in the upper right corner of the screen while something of ours is going on (flying another ship, looking through a
/// camera, being docked) and for short messages; plus the two keys. UI thread for the panel; the input callback only
/// queues commands.
/// </summary>
internal static class Hud
{
    private const string CameraKeyDefault = "Keyboard::NumpadAdd", ReleaseKeyDefault = "Keyboard::Numpad0";
    public static readonly string CameraKeyLabel = PluginKeys.Label("nextCamera", CameraKeyDefault);
    public static readonly string ReleaseKeyLabel = PluginKeys.Label("release", ReleaseKeyDefault);
    private static readonly DigitalInput CameraKey = PluginKeys.Get("nextCamera", CameraKeyDefault);
    private static readonly DigitalInput ReleaseKey = PluginKeys.Get("release", ReleaseKeyDefault);
    private const double MessageSeconds = 7;
    private const int MaxMessages = 4;

    private static int _installState; // 0 = not yet, 1 = installing, 2 = done
    private static Window? _window;
    private static Border? _panel;
    private static TextBlock? _text;
    private static readonly List<(string Text, DateTime Until)> Shown = new();
    private static bool _cameraWasDown, _releaseWasDown;

    /// <summary>Engine thread, 1 Hz: install once the main window exists.</summary>
    public static void EnsureInstalled()
    {
        if (!Hooks.Hud.On || !UiReady.Check())
            return; // too early: touching Dispatcher.UIThread now would black-screen the game (see UiReady)
        if (Interlocked.CompareExchange(ref _installState, 1, 0) != 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            bool ok = false;
            Hooks.Hud.Run(() => ok = Install());
            Interlocked.Exchange(ref _installState, ok ? 2 : 0);
        });
    }

    private static bool Install()
    {
        _window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var layer = _window == null ? null : OverlayLayer.GetOverlayLayer(_window);
        if (layer == null)
            return false;
        _text = new TextBlock { Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        _panel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 10, 14, 20)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(200, 70, 190, 255)),
            BorderThickness = new Thickness(0, 0, 2, 0),
            Padding = new Thickness(12, 8),
            Child = _text,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        Canvas.SetRight(_panel, 30);
        Canvas.SetTop(_panel, 30);   // upper right: clear of the Remote Control page and the other plugins' panels
        layer.Children.Add(_panel);
        // From here on the panel exists: report success even if a later step fails, so it's never added twice.
        try
        {
            new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Hooks.Hud.Run(Update)).Start();
            Singleton<InputDeviceManager>.Instance.OnBeforeProcessInput += OnInput;
            Log.Write($"HUD installed. Keys: {CameraKeyLabel} = next camera, {ReleaseKeyLabel} = release remote control / cancel docking.");
        }
        catch (Exception ex)
        {
            Log.Write($"HUD partly installed: {ex.Message}");
        }
        return true;
    }

    private static void Update()
    {
        Board.Typing = _window?.FocusManager?.GetFocusedElement() is TextBox;
        var now = DateTime.UtcNow;
        while (Board.Messages.TryDequeue(out var m))
        {
            Shown.RemoveAll(s => s.Text == m);
            Shown.Add((m, now.AddSeconds(MessageSeconds)));
            if (Shown.Count > MaxMessages)
                Shown.RemoveAt(0);
        }
        Shown.RemoveAll(s => s.Until < now);

        var lines = new List<string>();
        if (Board.Flight is { } f)
            lines.Add($"REMOTE CONTROL - {f.Ship}\n{f.Speed:0.0} m/s   {f.Distance:0} m away   Dampeners {(f.Dampeners ? "on" : "OFF")}\n{ReleaseKeyLabel}: release{(f.Cameras.Count > 0 ? $"   {CameraKeyLabel}: {(Board.Viewing == null ? $"look through its camera ({f.Cameras.Count})" : f.Cameras.Count > 1 ? "next camera" : "back to the cockpit view")}" : f.DeadCameras > 0 ? "\nIts camera is off, damaged or has no power" : "")}");
        if (Board.DockingOwnShip is { } d)
            lines.Add($"TRAFFIC CONTROL is flying this ship\n{d}\n{ReleaseKeyLabel}: take over");
        if (Board.Viewing is { } v)
            lines.Add($"CAMERA - {v.Name}{(ClientSide.Zoom > 1.01f ? $"   {ClientSide.Zoom:0.0}x" : "")}\nEscape: back to the cockpit view   Mouse wheel: zoom");
        lines.AddRange(Shown.Select(s => s.Text));
        _panel!.IsVisible = lines.Count > 0;
        if (lines.Count > 0)
            _text!.Text = string.Join("\n", lines);
    }

    private static void OnInput(InputDeviceManager dm)
    {
        Hooks.Hud.Run(() =>
        {
            if (dm.Keyboard is { } kb)
            {
                bool camera = kb.GetDigitalState(CameraKey), release = kb.GetDigitalState(ReleaseKey);
                if (!Board.Typing && Board.Seat != null)
                {
                    if (camera && !_cameraWasDown)
                        ClientSide.NextCamera();
                    if (release && !_releaseWasDown)
                    {
                        if (Board.Flight != null)
                            Board.ToServer.Enqueue(new ServerCommand(Command.StopRemote));
                        else if (Board.DockingOwnShip != null)
                            Board.ToServer.Enqueue(new ServerCommand(Command.CancelDocking));
                    }
                }
                _cameraWasDown = camera;
                _releaseWasDown = release;
            }
            if (Board.Viewing != null && dm.Mouse is { } mouse)
            {
                float wheel = mouse.GetAnalogState(MouseInputs.VerticalWheel);
                if (wheel != 0)
                    ClientSide.Zoom *= wheel > 0 ? 1.15f : 1 / 1.15f;
            }
        });
    }
}
