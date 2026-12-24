using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2RemoteCameraActionTraffic;

/// <summary>A ship's middle and which way it is turned (grid local to world).</summary>
internal readonly record struct ShipPose(Vector3D Position, Quaternion Orientation);

internal static class DockMath
{
    /// <summary>
    /// Where the ship is when its connector sits on the dock's: the two face each other at the same point. Of all the ways
    /// to do that it takes the one that turns the ship least, then rolled so that its up is square to the dock's.
    /// </summary>
    /// <param name="connector">The ship's connector, metres from the ship's middle, grid local.</param>
    /// <param name="outward">Which way that connector faces, grid local.</param>
    /// <param name="up">The ship's up, grid local.</param>
    public static ShipPose Mate(Quaternion ship, Vector3 connector, Vector3 outward, Vector3 up, Vector3D dock, Vector3 dockOut, Vector3 dockUp)
    {
        dockOut = Vector3.Normalize(dockOut);
        Vector3 facing = Vector3.Normalize(Vector3.Transform(outward, ship));
        Quaternion turned = Quaternion.Normalize(Between(facing, -dockOut, Vector3.Transform(up, ship)) * ship);

        // A connector in the ship's top or bottom has no "up" to go by; any other axis does as well.
        Vector3 reference = MathF.Abs(Vector3.Dot(up, outward)) < 0.9f ? up : Vector3.Cross(outward, MathF.Abs(outward.X) < 0.9f ? new Vector3(1, 0, 0) : new Vector3(0, 0, 1));
        Vector3 a = Flat(Vector3.Transform(reference, turned), dockOut), b = Flat(dockUp, dockOut);
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(a, b), dockOut), Vector3.Dot(a, b));
        float quarter = MathF.PI / 2;
        angle -= MathF.Round(angle / quarter) * quarter;
        turned = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(dockOut, angle) * turned);
        return new ShipPose(dock - (Vector3D)Vector3.Transform(connector, turned), turned);
    }

    /// <summary>How far the ship has to turn, degrees.</summary>
    public static double TurnDegrees(Quaternion from, Quaternion to) =>
        2 * Math.Acos(Math.Clamp(Math.Abs((double)Quaternion.Dot(from, to)), 0, 1)) * 180 / Math.PI;

    private static Vector3 Flat(Vector3 v, Vector3 normal)
    {
        v -= normal * Vector3.Dot(v, normal);
        if (v.Length() < 1e-3f)
        {
            v = Vector3.Cross(normal, MathF.Abs(normal.X) < 0.9f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0));
        }
        return Vector3.Normalize(v);
    }

    /// <summary>The shortest turn that takes one unit vector to another; for opposite ones, half a turn about <paramref name="spare"/>.</summary>
    private static Quaternion Between(Vector3 from, Vector3 to, Vector3 spare)
    {
        float cos = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (cos > 0.9999999f)
            return Quaternion.Identity;
        // Nearly opposite, the axis can't be told exactly: half a turn first, then the little that is left.
        if (cos < -0.99f)
            return Quaternion.Normalize(Between(-from, to, spare) * Quaternion.CreateFromAxisAngle(Flat(spare, from), MathF.PI));
        Vector3 cross = Vector3.Cross(from, to);
        float sin = cross.Length();
        return sin < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(cross / sin, MathF.Atan2(sin, cos));
    }
}

/// <summary>What the pilot needs to know every tick.</summary>
/// <param name="Mated">Where the ship is when it is docked.</param>
/// <param name="Out">Away from the dock, world unit vector.</param>
/// <param name="Docked">The two connectors hold on to each other.</param>
internal readonly record struct DockSight(ShipPose Mated, Vector3D Out, bool Docked);

internal enum DockEnd { None, Docked, Failed }

/// <summary>
/// Flies one ship to one dock: to a point in front of it, there it turns the way it has to be, goes straight in slowly,
/// and lets the connectors pull it on. Plain data in, stick out; the Game\ side reads the ship and holds the stick.
/// </summary>
internal sealed class DockPilot
{
    private const double InSpeed = 0.5, CreepSpeed = 0.2, Cruise = 30, TurnSpeed = 1.5;
    private const int Tries = 3;

    private readonly Navigator _nav;
    private readonly double _backOff;
    private Vector3D? _gate;
    private bool _gateKnown;
    private int _step = -1, _tries;
    private double _stepStart = double.NaN;

    /// <summary>The connectors should try to take hold of each other.</summary>
    public bool WantDock { get; private set; }
    public string Detail { get; private set; } = "Starting";
    public DockEnd End { get; private set; }
    public string Why { get; private set; } = "";
    public string Debug => $"step {_step}, {_nav.Debug}";

    public DockPilot(int number, double shipRadius)
    {
        _nav = new Navigator { Number = number };
        _backOff = Math.Max(6, shipRadius * 1.5 + 4);
    }

    public FlightCommand Tick(in ShipState ship, in DockSight sight, Surroundings around, double now)
    {
        if (double.IsNaN(_stepStart))
            _stepStart = now;
        WantDock = false;
        if (sight.Docked)
        {
            End = DockEnd.Docked;
            Detail = "Docked";
            return default;
        }
        Vector3D front = sight.Mated.Position + sight.Out * _backOff, inward = -sight.Out;
        var attitude = new Attitude((Vector3D)Vector3.Transform(ship.NoseAxis, sight.Mated.Orientation), (Vector3D)Vector3.Transform(ship.UpAxis, sight.Mated.Orientation));
        double z = Vector3D.Dot(ship.Position - front, inward);
        FlightCommand cmd;
        switch (_step)
        {
            case -1:
                var obstacles = _nav.WithBlockedSpots(around.Others, now);
                if (!_gateKnown)
                {
                    _gateKnown = true;
                    var room = new Clearance(around.ShipRadius);
                    if (RoutePlanner.InTightSpot(front, obstacles, room))
                        _gate = StraightOut(front, sight.Out, obstacles, room, around.Probe) ?? RoutePlanner.WayOut(front, obstacles, room, around.Probe);
                }
                // Right in front of the dock already: no need to go round by the gate.
                Vector3D off = ship.Position - front;
                if (off.Length() < 1.5 && ship.Velocity.Length() < 0.5)
                {
                    Next(0, now);
                    return FlightController.Hold(ship);
                }
                cmd = _nav.Steer(ship, new Destination(front, 0, _gate, front + attitude.Nose * 1000), Cruise, obstacles, around, now);
                Detail = $"On its way, {_nav.DistanceLeft:0} m to go{(_nav.Note.Length > 0 ? " - " + _nav.Note : "")}";
                if (_nav.GaveUp)
                    Fail("it can't find a clear way to the dock");
                else if (now - _stepStart > 1800)
                    Fail("it took too long to get there");
                return cmd;

            case 0:
                cmd = FlightController.FlyLine(ship, front, inward, 0, TurnSpeed, attitude);
                Detail = $"Lining up, {cmd.AlignmentDeg:0} degrees to turn";
                if (cmd.Distance < 0.4 && cmd.AlignmentDeg < 2 && cmd.Speed < 0.2)
                {
                    double clear = around.Probe.Clear(ship.Position, inward, _backOff - 1, 0, out string? what);
                    if (clear < (_backOff - 1) * 0.5)
                        Fail($"{what ?? "something"} is in the way of the dock");
                    else
                        Next(1, now);
                }
                else if (now - _stepStart > 120)
                    Again(now);
                return cmd;

            case 1:
                // To a metre short of it; the connectors see each other from further out than that.
                cmd = FlightController.FlyLine(ship, front, inward, _backOff - 1, InSpeed, attitude);
                WantDock = z > _backOff - 2.5;
                Detail = $"Going in, {Math.Max(0, _backOff - z):0.0} m to go";
                if (z > _backOff - 1.15 && cmd.Speed < 0.15)
                    Next(2, now);
                else if (now - _stepStart > 60 + _backOff * 4)
                    Again(now);
                return cmd;

            case 2:
                // Hands off the stick: the connectors pull the ship on by themselves.
                WantDock = true;
                Detail = "Connecting";
                if (now - _stepStart > 12)
                    Next(3, now);
                return default;

            default:
                // They didn't: fly the last metre, and a touch further, as it settles a little short of where it is sent.
                cmd = FlightController.FlyLine(ship, front, inward, _backOff + 0.1, CreepSpeed, attitude);
                WantDock = true;
                Detail = "Connecting";
                if (now - _stepStart > 20)
                    Again(now);
                return cmd;
        }
    }

    /// <summary>Straight away from the dock, as far as it takes to be clear of what is round it.</summary>
    private static Vector3D? StraightOut(Vector3D front, Vector3D dir, IReadOnlyList<Obstacle> obstacles, Clearance room, ISpaceProbe probe)
    {
        for (double far = 5; far < 2000; far += 5)
        {
            if (RoutePlanner.InTightSpot(front + dir * far, obstacles, room))
                continue;
            far += room.Wide - room.Tight;
            return probe.Clear(front, dir, far, 0, out _) >= far - 0.5 ? front + dir * far : null;
        }
        return null;
    }

    private void Next(int step, double now)
    {
        _step = step;
        _stepStart = now;
    }

    private void Again(double now)
    {
        Log.Write($"Docking step {_step} didn't work, try {_tries + 1} of {Tries}.");
        if (++_tries >= Tries)
            Fail("the connectors didn't take hold of each other");
        else
            Next(0, now);
    }

    private void Fail(string why)
    {
        End = DockEnd.Failed;
        Why = why;
        Detail = "Stopped: " + why;
    }
}
