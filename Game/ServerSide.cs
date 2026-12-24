using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>One of our blocks in the running world (server's copy).</summary>
internal sealed class Device
{
    public required int Id;
    public required BlockType Type;
    public required PowerableBlockComponent Block;
    public BlockSettings Settings => SettingsStore.Of(Block);
    /// <summary>Action Relay: sending a single signal until then.</summary>
    public double PulseUntil;
    /// <summary>Traffic Control: what it is doing.</summary>
    public string Status = "";

    public bool Alive => Block.Entity.CompositionData != null && Block.Grid != null;
    public bool Working => Alive && Block.Working;
    public CubeGridComponent Grid => Block.Grid;
    public string Name => Block.DisplayName.ToString();
    public string Ship => Block.Grid.DisplayName.ToString();
    public void Change(BlockSettings s) => SettingsStore.Set(Block, s);
    public override string ToString() => $"{Type} {Id} '{Name}' on '{Ship}'";
}

/// <summary>
/// The server's tick: keeps the list of our blocks, carries out what the screens and toolbars ask for, runs the action
/// relays, and hands on to <see cref="RemotePilot"/> and <see cref="TrafficServer"/>. Server scene thread only.
/// </summary>
internal static class ServerSide
{
    private const double ScanEvery = 0.5, RadioEvery = 0.1, PulseSeconds = 1.0;
    /// <summary>Seconds after a load in which power and antennas come up. Judging earlier would run relays' actions again.</summary>
    private const double RadioSettles = 3;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Dictionary<PowerableBlockComponent, Device> All = new();
    private static readonly Dictionary<string, double> LastLogged = new();
    private static Session? _session;
    private static AntennaConnectionsSessionComponent? _antennas;
    private static double _nextScan, _nextRadio;
    private static int _nextId = 1;
    private static object? _asked;

    public static double Now => Clock.Elapsed.TotalSeconds;
    public static Session World => _session!;
    public static IEnumerable<Device> Devices(BlockType type) => All.Values.Where(d => d.Type == type);
    /// <summary>The grid of the cockpit or control station the player sits in.</summary>
    public static CubeGridComponent? SeatGrid { get; private set; }

    public static void Tick(Session server)
    {
        double now = Now;
        if (!ReferenceEquals(server, _session))
        {
            Forget();
            _session = server;
            _nextRadio = now + RadioSettles;
            _antennas = server.SessionComponents.Components.OfType<AntennaConnectionsSessionComponent>().FirstOrDefault();
            Log.Write($"World running.{(_antennas == null ? " It has no antenna system: only blocks on the same ship can reach each other." : "")}");
        }
        while (Board.ToServer.TryDequeue(out var c))
            Guard("command " + c.What, () => Obey(c));
        if (now >= _nextScan)
        {
            _nextScan = now + ScanEvery;
            Guard("scan", () => { Scan(server); SeatGrid = FindSeat(server); });
            Guard("screens", Publish);
            _asked = null;
        }
        Guard("selection", () => FindSelected(server));
        if (now >= _nextRadio)
        {
            _nextRadio = now + RadioEvery;
            Guard("relays", () => Radio(now));
        }
        Guard("remote control", () => RemotePilot.Tick(now));
        Guard("traffic control", () => TrafficServer.Tick(now));
    }

    /// <summary>The world is gone, or another one is running.</summary>
    public static void Forget()
    {
        if (_session == null)
            return;
        All.Clear();
        SeatGrid = null;
        _session = null;
        _antennas = null;
        _nextScan = _nextRadio = 0;
        RemotePilot.Forget();
        TrafficServer.Forget();
        Asteroids.Forget();
        Board.Forget();
    }

    /// <summary>One thing going wrong must not stop the rest, nor fill the log.</summary>
    public static void Guard(string what, Action work)
    {
        try { work(); }
        catch (Exception e)
        {
            if (LastLogged.TryGetValue(what, out double t) && Now - t < 10)
                return;
            LastLogged[what] = Now;
            Log.Write($"Trouble with {what}: {e}");
        }
    }

    // ------------------------------------------------------------------ the blocks

    private static Device? DeviceOf(PowerableBlockComponent block)
    {
        if (All.TryGetValue(block, out var d))
            return d;
        if (Blocks.TypeOf(block.Definition?.Guid) is not { } type || block.Grid == null)
            return null;
        d = All[block] = new Device { Id = _nextId++, Type = type, Block = block };
        var s = d.Settings;
        Log.Write($"Found {d}{(type is BlockType.Relay or BlockType.Traffic ? $", channel {s.Channel}{(s.Sending ? ", sending" : "")}" : "")}.");
        if (s.Flown)
        {
            // Saved in flight: nobody holds the stick any more, but the ship came back with it still pushed.
            d.Change(s with { Flown = false });
            if (ShipControl.ReleaseLeftover(block.Grid.Entity))
                Log.Write($"'{d.Ship}' was being flown when the world was saved; its controls are released.");
        }
        return d;
    }

    private static void Scan(Session server)
    {
        var seen = new HashSet<PowerableBlockComponent>();
        foreach (var e in server.GetEntitiesOfType<PowerableBlockComponent>())
            if (e.TryGet<PowerableBlockComponent>() is { } block && Blocks.TypeOf(block.Definition?.Guid) != null && block.Grid != null && DeviceOf(block) != null)
                seen.Add(block);
        foreach (var gone in All.Keys.Where(b => !seen.Contains(b)).ToList())
            All.Remove(gone);
    }

    private static CubeGridComponent? FindSeat(Session server)
    {
        if (Board.Seat is not { } key)
            return null;
        CubeGridComponent? best = null;
        double nearest = 500;
        foreach (var e in server.GetEntitiesOfType<SeatComponent>())
            if (e.TryGet<CubeBlockComponent>() is { } block && Matches(block, key, out double distance) && distance < nearest)
                (best, nearest) = (block.Grid, distance);
        return best;
    }

    public static BlockKey KeyOf(CubeBlockComponent block) => new(block.Definition.Guid, block.GetFirstOccupiedCell(), block.Data.GetWorldTransform().Position);

    public static bool Matches(CubeBlockComponent block, BlockKey key, out double distance)
    {
        distance = double.MaxValue;
        if (block.Grid == null || block.Definition?.Guid != key.Definition || block.GetFirstOccupiedCell() != key.Cell)
            return false;
        distance = Vector3D.Distance(block.Data.GetWorldTransform().Position, key.Position);
        return true;
    }

    public static bool SameShip(CubeGridComponent a, CubeGridComponent b) => ReferenceEquals(a, b) || a.GetAllGridsInShip().Contains(b.Entity);

    /// <summary>Whether what is sent from one grid arrives at another: the same ship, or by antenna.</summary>
    public static bool Reaches(CubeGridComponent from, CubeGridComponent to) =>
        SameShip(from, to) || _antennas?.IsConnected(from.Entity, to.Entity, true) == true;

    private static void Publish()
    {
        var blocks = All.Values.Where(d => d.Alive).ToList();
        Board.Blocks = blocks.Select(d => new BlockView(d.Id, d.Type, d.Name, d.Ship, KeyOf(d.Block), d.Working, d.Settings, StatusOf(d), IsActive(d))).ToArray();
        var seat = SeatGrid;
        Board.OwnCameras = seat == null ? Array.Empty<CameraView>() : CamerasOf(seat);
        var ships = new List<RemoteShip>();
        if (seat != null)
        {
            Vector3D here = seat.Data.GetWorldTransform().Position;
            foreach (var d in blocks.Where(d => d.Type == BlockType.Remote && !ReferenceEquals(d.Grid, seat) && Reaches(seat, d.Grid)))
                ships.Add(new RemoteShip(d.Id, d.Ship, d.Name, Vector3D.Distance(here, d.Block.Data.GetWorldTransform().Position), RemotePilot.Problem(d), CamerasOf(d.Grid)));
        }
        Board.Ships = ships.OrderBy(s => s.Distance).ToArray();
        Board.ShipsNote = seat == null ? "Sit down in a cockpit or at a control station first."
            : ships.Count > 0 ? ""
            : "No ship in reach. It needs a Remote Control block, and both ships need a working antenna in range of each other.";
    }

    public static IReadOnlyList<CameraView> CamerasOf(CubeGridComponent grid)
    {
        var ship = grid.GetAllGridsInShip().ToHashSet();
        return Devices(BlockType.Camera).Where(d => d.Working && (ReferenceEquals(d.Grid, grid) || ship.Contains(d.Grid.Entity)))
            .OrderBy(d => ReferenceEquals(d.Grid, grid) ? 0 : 1).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id)
            .Select(d => new CameraView(d.Id, d.Name, true, KeyOf(d.Block))).ToArray();
    }

    /// <summary>How many cameras the ship has that show nothing: off, damaged or without power.</summary>
    public static int DeadCamerasOf(CubeGridComponent grid)
    {
        var ship = grid.GetAllGridsInShip().ToHashSet();
        return Devices(BlockType.Camera).Count(d => d.Alive && !d.Working && (ReferenceEquals(d.Grid, grid) || ship.Contains(d.Grid.Entity)));
    }

    private static bool IsActive(Device d) => d.Type switch
    {
        BlockType.Relay => Sends(d, Now),
        BlockType.Remote => RemotePilot.Flying == d,
        BlockType.Traffic => TrafficServer.IsBusy(d),
        _ => false,
    };

    private static string StatusOf(Device d)
    {
        if (!d.Block.Enabled)
            return "Off";
        if (!d.Block.Functional)
            return "Not finished, or damaged";
        if (!d.Working)
            return "No power";
        return d.Type switch
        {
            BlockType.Relay => (Sends(d, Now) ? "Sending" : "Not sending") + (d.Settings.Hearing ? ", receiving a signal" : ", no signal received"),
            BlockType.Remote => RemotePilot.Flying == d ? "Flying this ship by remote control" : TrafficServer.IsFlying(d.Grid) ? "Traffic control is flying this ship" : "Ready",
            BlockType.Traffic => d.Status.Length > 0 ? d.Status : "Waiting for a signal",
            _ => "Ready",
        };
    }

    /// <summary>The terminal knows blocks by secure ids; find out which of ours the selected one is.</summary>
    private static void FindSelected(Session server)
    {
        if (Board.Selected is not EntityId key || key.Equals(_asked))
            return;
        _asked = key;
        var entity = server.SessionComponents.Components.OfType<ISecureEntityIds>().FirstOrDefault()?.TryGetEntity(key, null);
        if (entity?.TryGet<PowerableBlockComponent>() is { } block && DeviceOf(block) is { } d)
            Board.Found = new FoundBlock(key, d.Id);
    }

    // ------------------------------------------------------------------ what players ask for

    private static void Obey(ServerCommand c)
    {
        switch (c.What)
        {
            case Command.StopRemote:
                RemotePilot.Stop("Remote control released");
                return;
            case Command.ToggleDampeners or Command.ToggleLights or Command.ToggleParking or Command.Boost:
                RemotePilot.Pass(c);
                return;
            case Command.CancelDocking when c.Id == 0:
                if (SeatGrid is { } mine)
                    TrafficServer.CancelShip(mine, "you took over");
                return;
        }
        if (All.Values.FirstOrDefault(d => d.Id == c.Id) is not { Alive: true } target)
            return;
        switch (c.What)
        {
            case Command.StartRemote when target.Type == BlockType.Remote:
                RemotePilot.Start(target);
                break;
            case Command.CancelDocking when target.Type == BlockType.Traffic:
                TrafficServer.Cancel(target, "cancelled at the Traffic Control block");
                break;
            case Command.SetChannel or Command.Pulse or Command.SetSending:
                Use(target.Block, c.What, c.Value);
                break;
        }
    }

    /// <summary>Works an Action Relay (or sets a Traffic Control's channel), from the terminal or a toolbar.</summary>
    public static bool Use(PowerableBlockComponent block, Command what, int value)
    {
        if (_session == null || DeviceOf(block) is not { } d || d.Type is not (BlockType.Relay or BlockType.Traffic))
            return false;
        var s = d.Settings;
        switch (what)
        {
            case Command.SetChannel:
                if (BlockSettings.Clamp(value) != s.Channel)
                    d.Change(s with { Channel = BlockSettings.Clamp(value) });
                return true;
            case Command.Pulse when d.Type == BlockType.Relay && d.Working:
                d.PulseUntil = Now + PulseSeconds;
                Log.Write($"{d} sends a signal on channel {s.Channel}.");
                return true;
            case Command.SetSending when d.Type == BlockType.Relay:
                d.Change(s with { Sending = value != 0 });
                return true;
            default:
                return false;
        }
    }

    /// <summary>A camera's toolbar slot was used. Only a seat the player is sitting in can show the picture.</summary>
    public static bool ViewCamera(PowerableBlockComponent block, BlockToolbarServerComponent toolbar)
    {
        if (_session == null || DeviceOf(block) is not { Type: BlockType.Camera } camera || Board.Seat is not { } seat || !Matches(toolbar.Block, seat, out double away) || away > 500)
            return false;
        if (!camera.Working)
        {
            Board.Messages.Enqueue($"{camera.Name} is off, damaged or has no power");
            return false;
        }
        Board.ToCamera.Enqueue(Board.Viewing?.Id == camera.Id ? null : new CameraView(camera.Id, camera.Name, true, KeyOf(block)));
        return true;
    }

    // ------------------------------------------------------------------ radio

    /// <summary>Whether this relay is on the air.</summary>
    public static bool Sends(Device d, double now) => d.Type == BlockType.Relay && d.Working && (d.Settings.Sending || now < d.PulseUntil);

    /// <summary>
    /// Works out who hears whom. A relay runs its first list of actions when a signal on its channel arrives and its
    /// second when the last such signal ends. It doesn't hear itself.
    /// </summary>
    private static void Radio(double now)
    {
        var senders = Devices(BlockType.Relay).Where(d => Sends(d, now)).ToList();
        var changed = new List<(Device Relay, bool Hearing)>();
        foreach (var r in Devices(BlockType.Relay))
        {
            if (!r.Working)
                continue;   // off or without power: that isn't the signal ending
            bool hearing = senders.Any(s => s != r && s.Settings.Channel == r.Settings.Channel && Reaches(s.Grid, r.Grid));
            if (hearing != r.Settings.Hearing)
                changed.Add((r, hearing));
        }
        foreach (var (r, hearing) in changed)
        {
            r.Change(r.Settings with { Hearing = hearing });
            Log.Write($"{r}: {(hearing ? "signal received" : "signal ended")} on channel {r.Settings.Channel}.");
            Guard($"the actions of relay {r.Id}", () => ActionsOf(r, hearing ? Blocks.HeardListId : Blocks.EndedListId)?.ActivateAllActions());
        }
        TrafficServer.Listen(senders, now);
    }

    private static BlockToolbarServerComponent? ActionsOf(Device relay, Guid list) =>
        relay.Block.Entity.Components.OfType<BlockToolbarServerComponent>().FirstOrDefault(t => t.Definition.Guid == list);
}
