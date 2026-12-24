using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen;
using Keen.VRage.Library.Localization;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>The terminal's "Remote Control" page: the ships in reach, and the one being flown with its cameras.</summary>
internal sealed class RemoteTab : UserControl
{
    private static PropertyInfo? _subScreens;

    private readonly TextBlock _flying = Ui.Text("", 18, FontWeight.SemiBold, wrap: true), _note = Ui.Text("", 15, wrap: true), _cameraNote = Ui.Text("", 15, wrap: true);
    private readonly StackPanel _now = new() { Spacing = 10 }, _cameras = new() { Spacing = 8 }, _ships = new() { Spacing = 8 };
    private readonly TerminalScreenViewModel _terminal;
    private readonly DispatcherTimer _timer;
    private string _camerasShown = "", _shipsShown = "";

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(TerminalScreenViewModel), "BuildScreenTree", typeof(RemoteTab), nameof(TreePostfix));
        _subScreens = f.NeedProperty(typeof(TerminalScreenViewModel), "SubScreens");
        f.Need("a setter for TerminalScreenViewModel.SubScreens", () => _subScreens?.SetMethod != null);
    }

    private static RemoteTab? _last;

    /// <summary>The game keeps the terminal's window between uses and never takes a page like this one out of it again,
    /// so the one from last time is taken out here.</summary>
    private static RemoteTab Fresh(TerminalScreenViewModel terminal)
    {
        if (_last is { Parent: Panel host } old)
            host.Children.Remove(old);
        return _last = new RemoteTab(terminal);
    }

    private static void TreePostfix(TerminalScreenViewModel __instance)
    {
        var pages = __instance.SubScreens.ToList();
        int at = pages.FindIndex(p => p.Id == TerminalScreenId.From(GridScreenMode.ControlPanel));
        if (at < 0)
        {
            Log.Write("The terminal has no Control page to put the Remote Control page next to.");
            return;
        }
        pages.Insert(at + 1, new TerminalSubScreen(pages[at].Category, new TerminalScreenId("Grid/RemoteControl"), LocKey.FromString("Remote Control"), true, typeof(RemoteTab), _ => Fresh(__instance)));
        _subScreens!.SetValue(__instance, pages.ToArray());
    }

    private RemoteTab(TerminalScreenViewModel terminal)
    {
        _terminal = terminal;
        var f = Hooks.Tab;
        _now.Children.Add(Ui.Section("Flying now"));
        _now.Children.Add(_flying);
        _now.Children.Add(Ui.Row(Ui.Button(f, "Release", () => Board.ToServer.Enqueue(new ServerCommand(Command.StopRemote)))));
        _now.Children.Add(Ui.Section("Fly it through a camera"));
        _now.Children.Add(_cameraNote);
        _now.Children.Add(_cameras);
        var page = new StackPanel { Margin = new Thickness(40, 24), Spacing = 12, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.AddRange(new Control[]
        {
            Ui.Text("Remote Control", 26, FontWeight.Bold), _now, Ui.Section("Ships in reach"), _note, _ships,
            Ui.Text($"Your stick goes to the ship you control; your own ship stays where it is. \"Control\" keeps your own view. \"Control through camera\" also shows what that ship's camera sees, and closes this screen.\n{Hud.CameraKeyLabel}: look through its camera, or the next one   {Hud.ReleaseKeyLabel}: release   Escape: back to the cockpit view", 14, wrap: true),
        });
        Content = new ScrollViewer { Content = page };
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => f.Run(Refresh));
        _timer.Stop();   // that constructor starts it
        AttachedToVisualTree += (_, _) => { _timer.Start(); f.Run(Refresh); };
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    /// <summary>The picture is behind this screen, so the screen makes way for it.</summary>
    private void Look(CameraView? camera)
    {
        Board.ToCamera.Enqueue(camera);
        _terminal.Close();
    }

    private void Refresh()
    {
        if (!IsVisible)
            return;
        var flight = Board.Flight;
        _now.IsVisible = flight != null;
        if (flight != null)
        {
            _flying.Text = $"{flight.Ship}, {flight.Distance:0} m away, {flight.Speed:0.0} m/s";
            Ui.Set(_cameraNote, (flight.Cameras.Count == 0 ? "This ship has no working camera. " : "") + (flight.DeadCameras > 0 ? $"{flight.DeadCameras} camera(s) on it are off, damaged or without power." : ""));
            var views = flight.Cameras.Select(c => ("Look through " + c.Name, (CameraView?)c)).ToList();
            if (Board.Viewing != null)
                views.Insert(0, ("Back to my own view", null));
            string shown = string.Join("|", views.Select(v => v.Item1 + v.Item2?.Id)) + Board.Viewing?.Id;
            if (shown != _camerasShown)
            {
                _camerasShown = shown;
                _cameras.Children.Clear();
                foreach (var (label, camera) in views)
                    _cameras.Children.Add(Ui.Row(Ui.Button(Hooks.Tab, (camera != null && Board.Viewing?.Id == camera.Id ? "> " : "") + label, () => Look(camera), 260)));
            }
        }
        var ships = Board.Ships;
        Ui.Set(_note, Board.ShipsNote);
        // Distances change all the time: only rebuild the buttons (and lose a click in progress) when something else does.
        string list = string.Join("|", ships.Select(s => $"{s.Id}{s.Ship}{s.Block}{s.Problem}{string.Join(",", s.Cameras.Select(c => c.Id + c.Name))}")) + flight?.Id;
        if (list != _shipsShown)
        {
            _shipsShown = list;
            _ships.Children.Clear();
            foreach (var s in ships)
            {
                var go = Ui.Button(Hooks.Tab, s.Id == flight?.Id ? "Flying" : "Control", () => Board.ToServer.Enqueue(new ServerCommand(Command.StartRemote, s.Id)));
                go.IsEnabled = s.Problem == null && s.Id != flight?.Id;
                var ship = new StackPanel { Spacing = 6, Children = { Ui.Row(go, Ui.Text(s.Ship, 16, FontWeight.SemiBold), Ui.Text("", 14)) } };
                if (s.Id != flight?.Id)
                    foreach (var c in s.Cameras)
                    {
                        var through = Ui.Button(Hooks.Tab, "Control through " + c.Name, () =>
                        {
                            Board.ToServer.Enqueue(new ServerCommand(Command.StartRemote, s.Id));
                            Look(c);
                        }, 260);
                        through.IsEnabled = s.Problem == null;
                        ship.Children.Add(Ui.Row(through));
                    }
                _ships.Children.Add(ship);
            }
        }
        for (int i = 0; i < ships.Count && i < _ships.Children.Count; i++)
            if (_ships.Children[i] is StackPanel { Children: [StackPanel { Children: [_, _, TextBlock text] }, ..] })
                text.Text = $"{ships[i].Distance:0} m   {ships[i].Block}   {ships[i].Cameras.Count} camera(s){(ships[i].Problem is { } p ? "   " + p : "")}";
    }
}
