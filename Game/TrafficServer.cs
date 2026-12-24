using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;
using AlignStatus = Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockCounterpartAlignmentComponent.Status;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// Traffic Control: when it hears an Action Relay on its channel and that relay's ship has a Remote Control block, it
/// takes the ship over and docks it at the nearest free connector of its own grid. Server scene thread only.
/// </summary>
internal static class TrafficServer
{
    private const double HostStill = 0.5;       // m/s: a dock on something that moves faster can't be flown to
    private const int MaxDocksTried = 3;

    /// <summary>One ship on its way to one dock.</summary>
    private sealed class Job
    {
        public required int Number;
        public required Device Tower, Remote;
        public required Entity Ship;
        public required CubeGridComponent Grid;
        public required ConnectorComponent Dock, Plug;
        public required ShipControl Control;
        public Vector3 Middle;
        public ShipProbe? Probe;
        public DockPilot? Pilot;
        public MechanicalBlockCounterpartAlignmentComponent? Align;
        public double Started, NextCheck, NextRefresh, NextTry, NextLog;
        public readonly HashSet<ConnectorComponent> Tried = new();
        public string Detail = "Starting";
        public string Name => Grid.DisplayName.ToString();
    }

    /// <summary>A signal some tower hears from a ship. Kept while it lasts, so one signal brings a ship in once.</summary>
    private sealed class Call
    {
        public bool Handled, Told;
        public double NextLook;
    }

    private static readonly List<Job> Jobs = new();
    private static readonly Dictionary<(Device Tower, Device Relay), Call> Calls = new();
    private static int _next = 1;

    public static bool IsFlying(CubeGridComponent grid) => Jobs.Any(j => ReferenceEquals(j.Grid, grid));
    public static bool IsBusy(Device tower) => Jobs.Any(j => j.Tower == tower);

    public static void Forget()
    {
        foreach (var j in Jobs)
            try { j.Probe?.Dispose(); } catch (Exception e) { Log.Write($"Docking {j.Number}: {e.Message}"); }
        Jobs.Clear();
        Calls.Clear();
    }

    public static void Cancel(Device tower, string why)
    {
        foreach (var j in Jobs.Where(j => j.Tower == tower).ToList())
            End(j, false, why);
    }

    public static void CancelShip(CubeGridComponent grid, string why)
    {
        foreach (var j in Jobs.Where(j => ServerSide.SameShip(j.Grid, grid)).ToList())
            End(j, false, why);
    }

    // ------------------------------------------------------------------ signals

    /// <summary>Ten times a second, with the relays that are on the air.</summary>
    public static void Listen(List<Device> senders, double now)
    {
        if (!Hooks.Traffic.On)
            return;
        var heard = new HashSet<(Device, Device)>();
        foreach (var s in senders)
            foreach (var tower in ServerSide.Devices(BlockType.Traffic))
                if (tower.Working && tower.Settings.Channel == s.Settings.Channel && !ReferenceEquals(tower.Grid, s.Grid) && ServerSide.Reaches(s.Grid, tower.Grid))
                    heard.Add((tower, s));
        foreach (var over in Calls.Keys.Where(k => !heard.Contains(k)).ToList())
        {
            if (!IsBusy(over.Tower))
                over.Tower.Status = "";
            Calls.Remove(over);
        }
        foreach (var key in heard)
            Calls.TryAdd(key, new Call());

        foreach (var ship in Calls.Where(c => !c.Value.Handled && now >= c.Value.NextLook).GroupBy(c => c.Key.Relay.Grid).ToList())
        {
            var calls = ship.ToList();
            foreach (var c in calls)
                c.Value.NextLook = now + 2;
            string? problem = Answer(ship.Key, calls.Select(c => c.Key.Tower).ToList(), now, out bool done);
            foreach (var (key, call) in calls)
            {
                call.Handled = done;
                if (problem == null || call.Told)
                    continue;
                call.Told = true;
                key.Tower.Status = $"{ship.Key.DisplayName}: {problem}";
                Log.Write($"{key.Tower} hears '{ship.Key.DisplayName}', but {problem}.");
                Board.Messages.Enqueue($"{key.Tower.Name}: can't dock {ship.Key.DisplayName} - {problem}");
            }
        }
    }

    /// <summary>A ship calls. Null if it is being brought in (or has nothing more to ask for).</summary>
    private static string? Answer(CubeGridComponent ship, List<Device> towers, double now, out bool done)
    {
        done = true;
        if (IsFlying(ship) || towers.Any(t => IsDockedAt(ship, t.Grid)))
            return null;   // on its way, or docked there already
        var remote = ServerSide.Devices(BlockType.Remote).FirstOrDefault(d => d.Working && ReferenceEquals(d.Grid, ship));
        if (remote == null)
            return "it has no working Remote Control block";
        done = false;     // the rest can change while the signal lasts
        if (FindDock(ship, remote, towers, new HashSet<ConnectorComponent>(), out var problem) is not var (tower, dock, plug))
            return problem;
        done = true;
        Begin(ship, remote, tower, dock, plug, now);
        return null;
    }

    private static List<ConnectorComponent> ConnectorsOf(CubeGridComponent grid)
    {
        var list = new List<ConnectorComponent>();
        grid.VisitAllBlocksWithComponent<ConnectorComponent>(list.Add, false);
        return list;
    }

    private static CubeGridComponent GridOf(ConnectorComponent c) => c.Entity.TryGet<CubeBlockComponent>()!.Grid;

    private static bool Usable(ConnectorComponent c) => c.Entity.TryGet<PowerableBlockComponent>() is { Functional: true, Enabled: true };

    /// <summary>These two hold on to each other (and not to others).</summary>
    private static bool Joined(ConnectorComponent a, ConnectorComponent b) =>
        a.IsConnected && b.IsConnected && Vector3D.Distance(a.WorldSpacePivotTransform.Position, b.WorldSpacePivotTransform.Position) < 0.3;

    private static bool IsDockedAt(CubeGridComponent ship, CubeGridComponent station)
    {
        var docks = ConnectorsOf(station).Where(c => c.IsConnected).ToList();
        return docks.Count > 0 && ConnectorsOf(ship).Any(p => docks.Any(d => Joined(p, d)));
    }

    private static double SpeedOf(CubeGridComponent grid) => grid.Entity.Data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity.Length() : 0;

    /// <summary>The free dock nearest to the ship that one of its own connectors fits, and the one that needs the least turning for it.</summary>
    private static (Device Tower, ConnectorComponent Dock, ConnectorComponent Plug)? FindDock(CubeGridComponent ship, Device remote, IEnumerable<Device> towers, HashSet<ConnectorComponent> skip, out string problem)
    {
        var plugs = ConnectorsOf(ship).Where(Usable).ToList();
        if (plugs.Count == 0)
        {
            problem = "it has no working connector";
            return null;
        }
        var taken = Jobs.Select(j => j.Dock).ToHashSet();
        Vector3D at = remote.Block.Data.GetWorldTransform().Position;
        bool any = false, moving = false, fits = false;
        var free = new List<(Device Tower, ConnectorComponent Dock, double Distance)>();
        foreach (var tower in towers)
        {
            if (SpeedOf(tower.Grid) > HostStill)
            {
                moving = true;
                continue;
            }
            foreach (var dock in ConnectorsOf(tower.Grid).Where(Usable))
            {
                any = true;
                if (!plugs.Any(p => p.IsAllowedCounterpart(dock)))
                    continue;
                fits = true;
                if (!dock.IsConnected && !taken.Contains(dock) && !skip.Contains(dock))
                    free.Add((tower, dock, Vector3D.Distance(at, dock.WorldSpacePivotTransform.Position)));
            }
        }
        problem = free.Count > 0 ? "" : !any && moving ? "the docks are moving" : !any ? "there is no working connector to dock at" : !fits ? "no connector there is the size of the ship's" : "no dock is free";
        if (free.Count == 0)
            return null;
        var best = free.MinBy(d => d.Distance);
        Quaternion facing = ship.Entity.Data.GetWorldTransform().Orientation;
        var plug = plugs.Where(p => p.IsAllowedCounterpart(best.Dock)).MinBy(p => DockMath.TurnDegrees(facing, Mated(ship.Entity, Vector3.Zero, UpOf(remote), p, best.Dock).Orientation))!;
        return (best.Tower, best.Dock, plug);
    }

    private static Vector3 UpOf(Device remote) => Vector3.Transform(Vector3.Up, remote.Block.Data.GetRelativeTransform().Orientation);
    private static Vector3 NoseOf(Device remote) => Vector3.Transform(Vector3.Forward, remote.Block.Data.GetRelativeTransform().Orientation);

    private static ShipPose Mated(Entity ship, Vector3 middle, Vector3 up, ConnectorComponent plug, ConnectorComponent dock)
    {
        var host = GridOf(dock).Entity.Data.GetWorldTransform();
        Matrix there = dock.GridSpacePivot, here = plug.GridSpacePivot;
        return DockMath.Mate(ship.Data.GetWorldTransform().Orientation, here.Translation - middle, plug.GridSpaceUnitPivot.Forward, up,
            WorldTransform.Transform((Vector3D)there.Translation, host),
            WorldTransform.TransformDirection(dock.GridSpaceUnitPivot.Forward, host),
            WorldTransform.TransformDirection(dock.GridSpaceUnitPivot.Up, host));
    }

    // ------------------------------------------------------------------ flying

    private static void Begin(CubeGridComponent grid, Device remote, Device tower, ConnectorComponent dock, ConnectorComponent plug, double now)
    {
        if (RemotePilot.Flying is { } flown && ReferenceEquals(flown.Grid, grid))
            RemotePilot.Stop("traffic control takes over");
        int number = _next++;
        var job = new Job
        {
            Number = number, Tower = tower, Remote = remote, Ship = grid.Entity, Grid = grid, Dock = dock, Plug = plug, Started = now,
            Control = new ShipControl(grid.Entity, grid, () => $"Docking {number}"),
            Align = plug.Entity.TryGet<MechanicalBlockCounterpartAlignmentComponent>(),
        };
        Jobs.Add(job);
        remote.Change(remote.Settings with { Flown = true });
        ShipControl.KeepAwake(job.Ship, true);
        Log.Write($"Docking {number}: {tower} brings in '{job.Name}', dock {Vector3D.Distance(remote.Block.Data.GetWorldTransform().Position, dock.WorldSpacePivotTransform.Position):0} m away.");
        Board.Messages.Enqueue($"{tower.Name} is bringing in {job.Name}");
    }

    public static void Tick(double now)
    {
        foreach (var j in Jobs.ToList())
        {
            try { Fly(j, now); }
            catch (Exception e)
            {
                Log.Write($"Docking {j.Number}: {e}");
                End(j, false, "something went wrong; see the plugin's log");
            }
        }
        var seat = ServerSide.SeatGrid;
        Board.DockingOwnShip = seat == null || Jobs.Count == 0 ? null : Jobs.FirstOrDefault(j => ReferenceEquals(j.Grid, seat))?.Detail;
        foreach (var t in Jobs.GroupBy(j => j.Tower))
            t.Key.Status = string.Join("\n", t.Select(j => $"{j.Name}: {j.Detail}"));
    }

    private static void Fly(Job j, double now)
    {
        if (!j.Tower.Working) { End(j, false, "the Traffic Control block stopped working"); return; }
        if (!j.Remote.Working || !ReferenceEquals(j.Remote.Grid, j.Grid)) { End(j, false, "the ship's Remote Control block stopped working"); return; }
        if (j.Dock.Entity.CompositionData == null || j.Plug.Entity.CompositionData == null) { End(j, false, "a connector is gone"); return; }
        j.Ship.Data.TryRemove<TargetControlData>();   // a pilot in the seat is aiming; the autopilot turns the ship

        bool docked = Joined(j.Plug, j.Dock);
        if (j.Pilot == null && !docked)
        {
            if (!LetGo(j, now))
                return;
            j.Middle = ShipControl.Middle(j.Ship);
            if (!ShipControl.TryRead(j.Ship, j.Middle, out var first)) { End(j, false, "the ship can't be read"); return; }
            if (ShipControl.MissingThrust(first) is { } missing) { End(j, false, missing); return; }
            j.Control.Setup();
            j.Probe = new ShipProbe(ServerSide.World, j.Ship, j.Grid, j.Middle);
            j.Probe.Refresh();
            j.NextRefresh = now + 1;
            j.Pilot = new DockPilot(j.Number, j.Probe.ShipRadius);
            Log.Write($"Docking {j.Number}: {j.Probe.Summary}.");
        }
        if (docked)
        {
            End(j, true, "");
            return;
        }
        if (now >= j.NextCheck)
        {
            j.NextCheck = now + 0.5;
            if (!ServerSide.Reaches(j.Tower.Grid, j.Grid)) { End(j, false, "out of antenna range"); return; }
            if (SpeedOf(GridOf(j.Dock)) > HostStill * 2) { End(j, false, "the dock is moving"); return; }
            if (!Usable(j.Plug)) { End(j, false, "the ship's connector stopped working"); return; }
            if (j.Dock.IsConnected || !Usable(j.Dock))
            {
                Elsewhere(j, "the dock was taken", now);
                return;
            }
            j.Control.SetSpeedLimiter(off: true);
        }
        if (now >= j.NextRefresh)
        {
            j.NextRefresh = now + 1;
            j.Probe!.Refresh();
        }
        if (!ShipControl.TryRead(j.Ship, j.Middle, out var ship)) { End(j, false, "the ship can't be read"); return; }
        ship.Nose = NoseOf(j.Remote);
        var mated = Mated(j.Ship, j.Middle, ship.UpAxis, j.Plug, j.Dock);
        Vector3D outward = WorldTransform.TransformDirection(j.Dock.GridSpaceUnitPivot.Forward, GridOf(j.Dock).Entity.Data.GetWorldTransform());
        var pilot = j.Pilot!;
        var cmd = pilot.Tick(ship, new DockSight(mated, outward, false), new Surroundings(j.Probe!.ShipRadius, j.Probe.Others, j.Probe, Array.Empty<ScoutTrack>()), now);
        j.Detail = pilot.Detail;
        if (now >= j.NextLog)
        {
            j.NextLog = now + 5;
            Log.Write($"Docking {j.Number}: {pilot.Detail}; {pilot.Debug}, speed {ship.Velocity.Length():0.0} m/s, {Vector3D.Distance(ship.Position, mated.Position):0.0} m from docked.");
        }
        if (pilot.End == DockEnd.Failed)
        {
            Elsewhere(j, pilot.Why, now);
            return;
        }
        j.Control.Write(cmd);
        if (pilot.WantDock)
            TryDock(j, now);
        else
            StopAligning(j);
    }

    /// <summary>Lets go of wherever the ship is docked or parked now. True once it is free.</summary>
    private static bool LetGo(Job j, double now)
    {
        var held = ConnectorsOf(j.Grid).Where(c => c.IsConnected && HoldsShip(c, j.Ship)).ToList();
        if (held.Count == 0 && !j.Grid.HasActiveParkingBrake)
            return true;
        j.Detail = "Letting go of where it is docked or parked";
        if (now - j.Started > 15)
        {
            End(j, false, "it can't let go of where it is docked or parked");
            return false;
        }
        if (now < j.NextTry)
            return false;
        j.NextTry = now + 1;
        if (j.Grid.HasActiveParkingBrake)
            RemotePilot.ToggleParking(j.Grid);
        else
            foreach (var c in held)
                c.RequestDisconnect();
        return false;
    }

    /// <summary>Whether this connector ties the ship to something at least as heavy. A small craft it carries stays on.</summary>
    private static bool HoldsShip(ConnectorComponent c, Entity ship) =>
        !c.GetConnectedRoot().Data.TryGet<RigidBodyMassProperties>(out var other) || !ship.Data.TryGet<RigidBodyMassProperties>(out var own) || other.InvMass <= own.InvMass;

    private static void TryDock(Job j, double now)
    {
        if (now < j.NextTry)
            return;
        j.NextTry = now + 1;
        if (j.Align != null && (j.Align.CurrentStatus & AlignStatus.Aligning) == 0)
            j.Align.RequestStartAligning();   // does nothing until the other connector is in reach
        j.Plug.RequestConnect();              // nor does this, until the two are in line
    }

    private static void StopAligning(Job j)
    {
        if (j.Align != null && !j.Plug.IsConnected && (j.Align.CurrentStatus & AlignStatus.Aligning) != 0)
            j.Align.RequestStopAligning();
    }

    /// <summary>This dock is no good; is there another?</summary>
    private static void Elsewhere(Job j, string why, double now)
    {
        StopAligning(j);
        j.Tried.Add(j.Dock);
        if (j.Tried.Count >= MaxDocksTried || FindDock(j.Grid, j.Remote, new[] { j.Tower }, j.Tried, out _) is not var (_, dock, plug))
        {
            End(j, false, why);
            return;
        }
        Log.Write($"Docking {j.Number}: {why}; trying another dock.");
        j.Dock = dock;
        j.Plug = plug;
        j.Align = plug.Entity.TryGet<MechanicalBlockCounterpartAlignmentComponent>();
        j.Pilot = new DockPilot(j.Number, j.Probe?.ShipRadius ?? 10);
        j.Control.Write(default);
    }

    private static void End(Job j, bool docked, string why)
    {
        Jobs.Remove(j);
        string name = j.Grid.Entity.CompositionData != null ? j.Name : "the ship";
        if (j.Ship.CompositionData != null)
        {
            if (!docked && j.Plug.Entity.CompositionData != null)
                j.Control.Release("the connector", () => StopAligning(j));
            j.Control.Release("the stick", () => ShipControl.ReleaseLeftover(j.Ship));
            j.Control.Release("the physics", () => ShipControl.KeepAwake(j.Ship, false));
        }
        if (j.Probe != null)
            j.Control.Release("the probe", j.Probe.Dispose);
        if (j.Remote.Alive)
            j.Remote.Change(j.Remote.Settings with { Flown = false });
        j.Tower.Status = docked ? $"{name}: docked" : $"{name}: {why}";
        Log.Write($"Docking {j.Number}: {(docked ? "docked" : "stopped, " + why)} after {ServerSide.Now - j.Started:0} s.");
        Board.Messages.Enqueue(docked ? $"{name} is docked" : $"{name} is not docked: {why}");
    }
}
