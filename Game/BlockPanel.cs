using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// The four blocks' own settings on the terminal's Control page, under the game's for the selected block (name, on/off
/// switch, and the relay's lists of actions). Shown only while one of our blocks is the whole selection.
/// </summary>
internal sealed class BlockPanel : UserControl
{
    private readonly BlockControlsScreen _screen;
    private readonly TextBlock _title = Ui.Section(""), _status = Ui.Text("", 18, FontWeight.SemiBold, wrap: true), _channel = Ui.Text("", 18, FontWeight.SemiBold), _help = Ui.Text("", 14, wrap: true);
    private readonly TextBox _type = new() { Width = 90, MaxLength = 3 };
    private readonly StackPanel _radio;
    private readonly Button _send, _hold, _look, _fly, _cancel;
    private readonly DispatcherTimer _timer;
    private BlockView? _now;

    /// <summary>UI thread, as the game builds its view: puts the panel below the list of the block's own settings.</summary>
    public static void AddTo(BlockControlsScreen screen)
    {
        var scroll = (screen.Content as Panel)?.Children.OfType<ScrollViewer>().FirstOrDefault();
        if (scroll?.Content is not Control list)
        {
            Log.Write("The Control page is laid out differently than expected; the blocks' own settings can't be shown there.");
            return;
        }
        var panel = new BlockPanel(screen);
        if (list is Panel shared)
        {
            shared.Children.Add(panel);   // another plugin got here first
            return;
        }
        scroll.Content = null;
        var both = new StackPanel();
        both.Children.Add(list);
        both.Children.Add(panel);
        scroll.Content = both;
    }

    private BlockPanel(BlockControlsScreen screen)
    {
        _screen = screen;
        IsVisible = false;
        var f = Hooks.Panel;
        Button Step(string label, int by) => Ui.Button(f, label, () => { if (_now != null) SetChannel(_now.Settings.Channel + by); }, 60);
        _radio = new StackPanel { Spacing = 8 };
        _radio.Children.Add(Ui.Row(Ui.Text("Channel", 14), _channel, Step("-10", -10), Step("-1", -1), Step("+1", 1), Step("+10", 10)));
        _radio.Children.Add(Ui.Row(Ui.Text("Or type it (1-256)", 14), _type, Ui.Button(f, "Set", SetTyped, 70)));
        _send = Ui.Button(f, "Send signal once", () => Send(Command.Pulse));
        _hold = Ui.Button(f, "", () => { if (_now != null) Send(Command.SetSending, _now.Settings.Sending ? 0 : 1); });
        _look = Ui.Button(f, "", () => { if (_now != null) Board.ToCamera.Enqueue(Board.Viewing?.Id == _now.Id ? null : new CameraView(_now.Id, _now.Name, _now.Working, _now.Key)); });
        _fly = Ui.Button(f, "", () => { if (_now != null) Board.ToServer.Enqueue(Board.Flight?.Id == _now.Id ? new ServerCommand(Command.StopRemote) : new ServerCommand(Command.StartRemote, _now.Id)); });
        _cancel = Ui.Button(f, "Cancel docking", () => Send(Command.CancelDocking));

        var page = new StackPanel { Margin = new Thickness(0, 12, 0, 12), Spacing = 10, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.AddRange(new Control[] { _title, _status, _radio, Ui.Row(_send, _hold, _look, _fly, _cancel), _help });
        Content = page;

        _type.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                f.Run(SetTyped);
        };
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => f.Run(Refresh));
        _timer.Stop();   // that constructor starts it
        AttachedToVisualTree += (_, _) => { _timer.Start(); f.Run(Refresh); };
        DetachedFromVisualTree += (_, _) => { _timer.Stop(); Board.Selected = null; };
    }

    private (object Key, BlockType Type)? Selected() =>
        _screen.DataContext is ControlPanelViewModel vm && vm.BlockTerminalSelection is { Count: 1 } picked && picked[0] is ControlPanelEntityViewModel block
        && Blocks.TypeOf(block.VisualsDetailModel?.BlockDefinition?.Guid) is { } type ? (block.Model.EntityId, type) : null;

    private void Send(Command what, int value = 0)
    {
        Refresh();   // the selection may just have changed
        if (_now != null)
            Board.ToServer.Enqueue(new ServerCommand(what, _now.Id, value));
    }

    private void SetChannel(int channel) => Send(Command.SetChannel, BlockSettings.Clamp(channel));

    private void SetTyped()
    {
        if (int.TryParse(_type.Text?.Trim(), out int channel))
            SetChannel(channel);
        _type.Text = "";
    }

    private void Refresh()
    {
        var selected = Selected();
        if (!Equals(selected?.Key, Board.Selected))
            Board.Selected = selected?.Key;
        IsVisible = selected != null;
        _now = selected != null && Board.Found is { } found && found.Key.Equals(selected.Value.Key) ? Board.Blocks.FirstOrDefault(b => b.Id == found.Id) : null;
        if (selected is not var (_, type))
            return;
        IsEnabled = _now != null;
        _title.Text = type switch { BlockType.Camera => "CAMERA", BlockType.Remote => "REMOTE CONTROL", BlockType.Relay => "ACTION RELAY", _ => "TRAFFIC CONTROL" };
        _status.Text = _now?.Status ?? "Waiting for the block...";
        _radio.IsVisible = type is BlockType.Relay or BlockType.Traffic;
        Ui.Set(_channel, (_now?.Settings.Channel ?? 1).ToString());
        bool seated = Board.Seat != null;
        _send.IsVisible = _hold.IsVisible = type == BlockType.Relay;
        Ui.Label(_hold, _now?.Settings.Sending == true ? "Stop sending" : "Send continuously");
        _look.IsVisible = type == BlockType.Camera && seated;
        Ui.Label(_look, _now != null && Board.Viewing?.Id == _now.Id ? "Back to the cockpit view" : "View through camera");
        _fly.IsVisible = type == BlockType.Remote && seated && (_now?.Active == true || _now != null && Board.Ships.Any(s => s.Id == _now.Id));
        Ui.Label(_fly, _now?.Active == true ? "Release" : "Control this ship");
        _cancel.IsVisible = type == BlockType.Traffic && _now?.Active == true;
        _help.Text = type switch
        {
            BlockType.Camera => "To look through it while flying, put it on your cockpit's toolbar and choose \"View through camera\". Escape goes back to the cockpit view.",
            BlockType.Remote => "Lets you fly this ship from the seat of another one, on the terminal's Remote Control page. Both need a working antenna. The arrow on the block points forward; its green mark is up.",
            BlockType.Relay => "Set what happens when a signal arrives, and when it ends, in the two lists of actions on this page. A relay doesn't react to its own signal.",
            _ => "Brings in ships that signal on this channel with an Action Relay and have a Remote Control block: each one is flown to the nearest free connector on this grid and docked. Both sides need a working antenna.",
        };
    }
}
