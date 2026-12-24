using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// Remote control, the server's half: puts the stick of the player's own cockpit into the hands of another ship. "Forward"
/// is where the arrow on that ship's Remote Control block points. The other half, taking the stick away from the
/// player's own ship, is <see cref="ClientSide"/>. Server scene thread only.
/// </summary>
internal static class RemotePilot
{
    private const long StickStaleMs = 500;

    private static MethodBase? _toggleParking, _toggleLights;
    private static Entity? _ship;
    private static double _nextCheck;

    /// <summary>The Remote Control block in use.</summary>
    public static Device? Flying { get; private set; }

    public static void Declare(Feature f)
    {
        _toggleParking = f.NeedMethod(typeof(CubeGridComponent), "ToggleParkingBrakesInternal", Type.EmptyTypes);
        _toggleLights = f.NeedMethod(typeof(CubeGridComponent), "ToggleLights_Impl", Type.EmptyTypes);
    }

    public static void ToggleParking(CubeGridComponent grid) => _toggleParking!.Invoke(grid, null);

    /// <summary>Why a ship can't be flown right now, for the player; null if it can.</summary>
    public static string? Problem(Device remote) =>
        !remote.Block.Enabled ? "Its Remote Control block is off"
        : !remote.Working ? "Its Remote Control block has no power or is damaged"
        : TrafficServer.IsFlying(remote.Grid) ? "Traffic control is docking it"
        : null;

    public static void Start(Device remote)
    {
        if (!Hooks.Remote.On)
            return;
        if (Flying == remote)
            return;
        Stop(null);
        string? problem = ServerSide.SeatGrid is not { } seat ? "Sit down in a cockpit or at a control station first"
            : ReferenceEquals(seat, remote.Grid) ? "You are already sitting in that ship"
            : !ServerSide.Reaches(seat, remote.Grid) ? "Out of antenna range"
            : Problem(remote);
        if (problem != null)
        {
            Board.Messages.Enqueue($"Can't control {remote.Ship}: {problem}");
            return;
        }
        Flying = remote;
        _ship = remote.Grid.Entity;
        _nextCheck = 0;
        remote.Change(remote.Settings with { Flown = true });
        ShipControl.KeepAwake(_ship, true);
        _ship.Data.TryRemove<TargetControlData>();   // where a pilot who left was last aiming
        Log.Write($"Remote control of '{remote.Ship}' started, by {remote}.");
        Show();
        if (Board.Flight is { } f)
            Log.Write($"  Its cameras: {(f.Cameras.Count > 0 ? string.Join(", ", f.Cameras.Select(c => c.Name)) : "none")}{(f.DeadCameras > 0 ? $"; {f.DeadCameras} not working" : "")}.");
    }

    public static void Stop(string? message)
    {
        if (Flying is not { } remote)
            return;
        Flying = null;
        Board.Flight = null;
        var ship = _ship;
        _ship = null;
        string name = remote.Alive ? remote.Ship : "the ship";
        Log.Write($"Remote control of '{name}' ended{(message == null ? "" : ": " + message)}.");
        if (message != null)
            Board.Messages.Enqueue($"{name}: {message}");
        if (remote.Alive)
            remote.Change(remote.Settings with { Flown = false });
        if (ship?.CompositionData == null)
            return;
        ShipControl.ReleaseLeftover(ship);
        ShipControl.KeepAwake(ship, false);
    }

    public static void Forget()
    {
        Flying = null;
        _ship = null;
    }

    public static void Tick(double now)
    {
        if (Flying is not { } remote)
            return;
        if (!Hooks.Remote.On)
        {
            Stop("remote control had an error and is switched off; see the plugin's log");
            return;
        }
        if (!remote.Alive || !ReferenceEquals(remote.Grid.Entity, _ship))
        {
            Stop("its Remote Control block is gone");
            return;
        }
        if (Board.Seat == null)
        {
            Stop("you left the controls, so it is released");
            return;
        }
        if (now >= _nextCheck)
        {
            _nextCheck = now + 0.25;
            string? why = Problem(remote) ?? (ServerSide.SeatGrid is { } seat && !ServerSide.Reaches(seat, remote.Grid) ? "out of antenna range" : null);
            if (why != null)
            {
                Stop("remote control lost - " + why);
                return;
            }
            Show();
        }
        var stick = Board.Stick;
        bool live = stick != null && Environment.TickCount64 - stick.At < StickStaleMs;
        Vector3 move = live ? stick!.Move : Vector3.Zero, turn = live ? stick!.Turn : Vector3.Zero;
        var inputs = new MovementInputs
        {
            Right = move.X, Up = move.Y, Backward = move.Z,
            Pitch = turn.X, Yaw = turn.Y, RollRight = turn.Z,
        };
        Quaternion? facing = remote.Block.Data.GetRelativeTransform().Orientation;
        _ship!.Data.UpdateControlData(in inputs, in facing, true);
    }

    /// <summary>Keys that belong to the ship being flown, not to the one the player sits in.</summary>
    public static void Pass(ServerCommand c)
    {
        if (Flying is not { Alive: true } remote)
            return;
        var grid = remote.Grid;
        switch (c.What)
        {
            case Command.ToggleDampeners: grid.Entity.Data.ToggleDampeners(); break;
            case Command.ToggleLights: _toggleLights!.Invoke(grid, null); break;
            case Command.ToggleParking: ToggleParking(grid); break;
            case Command.Boost:
                if (grid.Entity.TryGet<GridSpeedLimitComponent>() is { } limit)
                    limit.BoostEnabled = c.Value != 0;
                break;
        }
        Show();
    }

    private static void Show()
    {
        if (Flying is not { Alive: true } remote)
            return;
        var data = remote.Grid.Entity.Data;
        double distance = ServerSide.SeatGrid is { } seat ? Vector3D.Distance(seat.Data.GetWorldTransform().Position, data.GetWorldTransform().Position) : 0;
        double speed = data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity.Length() : 0;
        Board.Flight = new RemoteFlight(remote.Id, remote.Ship, distance, speed, data.TryGet<DampeningData>(out _), ServerSide.CamerasOf(remote.Grid), ServerSide.DeadCamerasOf(remote.Grid));
    }
}
