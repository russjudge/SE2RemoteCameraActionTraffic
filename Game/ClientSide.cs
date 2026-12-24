using HarmonyLib;
using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using CockpitInput = Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// The player's half: which seat the player is in, where the stick goes (their own ship, or the one flown by remote control),
/// and looking through a camera. Client scene thread, except where noted.
/// </summary>
internal static class ClientSide
{
    /// <summary>Metres from the middle of a camera block to just outside its lens.</summary>
    private const double LensAhead = 0.17;
    private const float MaxZoom = 8;

    private static FieldInfo? _inputs, _block, _targetMode, _defaultFov;
    private static MethodBase? _switchMode, _readStick;

    private static Session? _session;
    private static ClientPlayersSessionComponent? _players;
    private static CockpitInput? _handler;
    private static CubeBlockComponent? _seat;
    private static bool _switchedMode;                 // the aiming mode was changed by us
    private static bool _flying;                       // the stick goes to another ship
    private static Vector3 _turn;
    private static long _turnAt, _seatAt, _lookAt;

    private static CameraComponent? _render;
    private static PowerableBlockComponent? _camera;
    private static WorldTransform _original, _ours;    // the game's own view, and the last one put in its place
    private static bool _replaced, _remoteView;
    private static MovementInputs _held;
    private static float _zoom = 1, _zoomShown = 1;

    /// <summary>Times the mouse wheel was turned while looking through a camera (any thread).</summary>
    public static float Zoom { get => Volatile.Read(ref _zoom); set => Volatile.Write(ref _zoom, Math.Clamp(value, 1, MaxZoom)); }

    public static void DeclareSeat(Feature f) => _block = f.NeedField(typeof(CockpitInput), "_observedBlock");

    public static void DeclareControls(Feature f)
    {
        _inputs = f.NeedField(typeof(CockpitInput), "_movementInputs");
        _targetMode = f.NeedField(typeof(CockpitInput), "_targetBasedGyro");
        _switchMode = f.NeedMethod(typeof(CockpitInput), "SwitchGyroMode", new[] { typeof(bool) });
        _readStick = f.NeedMethod(typeof(CockpitInput), "UpdateControlData", Type.EmptyTypes);
        var hooks = typeof(ClientSide);
        f.Prefix(typeof(CockpitInput), "UpdateControlData", hooks, nameof(StickPrefix));
        f.Postfix(typeof(CockpitInput), "UpdateControlData", hooks, nameof(StickPostfix));
        f.Prefix(typeof(CockpitInput), "UpdateRotationData", hooks, nameof(StickPrefix));
        f.Postfix(typeof(CockpitInput), "UpdateRotationData", hooks, nameof(TurnPostfix));
        f.Prefix(typeof(CockpitInput), "ToggleDampeners", hooks, nameof(DampenersPrefix));
        f.Prefix(typeof(CockpitInput), "ToggleLights", hooks, nameof(LightsPrefix));
        f.Prefix(typeof(CockpitInput), "ToggleParkingBrakes", hooks, nameof(ParkingPrefix));
        f.Prefix(typeof(CockpitInput), "HandleBoost", hooks, nameof(BoostPrefix));
    }

    public static void DeclareCamera(Feature f)
    {
        f.Prefix(typeof(CameraComponent), "Update", typeof(ClientSide), nameof(CameraPrefix));
        f.Prefix(typeof(SessionInGameUISessionComponent), "CreateInGameMenuScreen", typeof(ClientSide), nameof(MenuPrefix));
        _defaultFov = f.NeedField(typeof(CameraComponent), "_defaultFov");
    }

    // ------------------------------------------------------------------ every tick

    public static void Tick(Session client)
    {
        if (!ReferenceEquals(client, _session))
        {
            Forget();
            _session = client;
            _players = client.SessionComponents.Components.OfType<ClientPlayersSessionComponent>().FirstOrDefault();
        }
        var player = _players?.LocalPlayerController;
        FindSeat(player);
        Hooks.Camera.Run(() => Look(client, player));
        if (Hooks.Remote.On)
            Hooks.Remote.Run(Steer);
        else
        {
            _flying = false;
            Board.Stick = null;
        }
    }

    /// <summary>The world is gone. Nothing of it may be touched any more.</summary>
    public static void Forget()
    {
        _session = null;
        _players = null;
        _handler = null;
        _seat = null;
        _render = null;
        _camera = null;
        _flying = _switchedMode = _replaced = false;
        _zoom = _zoomShown = 1;
        Board.Seat = null;
        Board.Stick = null;
        Board.Viewing = null;
        Board.ToCamera.Clear();
    }

    private static void FindSeat(PlayerControllerComponent? player)
    {
        CockpitInput? handler = null;
        if (player != null)
            for (int i = player.ControlledEntities.Count - 1; i >= 0 && handler == null; i--)
                handler = player.ControlledEntities[i].InputHandler?.TryGet<CockpitInput>();
        var seat = handler == null ? null : _block!.GetValue(handler) as CubeBlockComponent;
        if (seat?.Entity.CompositionData == null || seat.Grid == null)
            seat = null;
        if (!ReferenceEquals(handler, _handler))
        {
            _handler = handler;
            _switchedMode = false;
            _flying = false;
        }
        long now = Environment.TickCount64;
        if (seat == null)
            Board.Seat = null;
        else if (!ReferenceEquals(seat, _seat) || now - _seatAt > 250)
        {
            _seatAt = now;
            Board.Seat = ServerSide.KeyOf(seat);
        }
        _seat = seat;
    }

    /// <summary>Hands the stick to the ship flown by remote control, and back.</summary>
    private static void Steer()
    {
        if (_handler == null || _seat == null)
        {
            Board.Stick = null;
            return;
        }
        bool flying = Board.Flight != null, docking = Board.DockingOwnShip != null;
        // Aiming with the mouse at a point ahead of the cockpit makes no sense for another ship or from a camera, and it
        // stops working while that point is out of the picture. Turning by the stick does.
        bool want = flying || docking || Board.Viewing != null;
        if (want && _targetMode!.GetValue(_handler) is true)
        {
            _switchMode!.Invoke(_handler, new object[] { false });
            _switchedMode = true;
        }
        else if (!want && _switchedMode)
        {
            _switchedMode = false;
            _switchMode!.Invoke(_handler, new object[] { true });
        }
        if (flying != _flying)
        {
            _flying = flying;
            _held = default;
            if (flying)
                LetGo();
            if (!docking)
                _readStick!.Invoke(_handler, null);   // keys still held count for the other ship, or for the own one again
        }
        if (!flying)
        {
            Board.Stick = null;
            return;
        }
        // The Joystick plugin also writes its turning straight onto the own ship, between the game's own steps.
        var own = _seat.Grid.Entity.Data;
        if (!docking && own.TryGet<AngularControlData>(out var left) && left.TargetAngularVelocity.LengthSquared() > 0)
        {
            left.TargetAngularVelocity = Vector3.Zero;
            own.Set(left);
        }
        var i = _held;
        long now = Environment.TickCount64;
        Board.Stick = new Stick(new Vector3(i.Right - i.Left, i.Up - i.Down, i.Backward - i.Forward), now - _turnAt < 250 ? _turn : Vector3.Zero, now);
    }

    /// <summary>The player's own ship: hands off the stick. With dampeners on it stays where it is.</summary>
    private static void LetGo()
    {
        Quaternion? facing = _seat!.Data.GetRelativeTransform().Orientation;
        _seat.Grid.Entity.Data.UpdateControlData(default(MovementInputs), in facing, false);
    }

    // ------------------------------------------------------------------ the cockpit's own input code

    private static bool Mine(object handler) => ReferenceEquals(handler, _handler) && _seat != null;

    /// <summary>While traffic control flies the ship the player sits in, the stick does nothing.</summary>
    private static bool StickPrefix(CockpitInput __instance) => !(Board.DockingOwnShip != null && Mine(__instance));

    /// <summary>First in line: the Joystick plugin adds its stick to the game's values only for the length of this call
    /// and takes it out again in its own postfix.</summary>
    [HarmonyPriority(Priority.First)]
    private static void StickPostfix(CockpitInput __instance)
    {
        if (!_flying || !Mine(__instance) || Board.DockingOwnShip != null)
            return;
        _held = (MovementInputs)_inputs!.GetValue(__instance)!;
        LetGo();
    }

    /// <summary>The game has worked out how fast to turn from mouse, keys and roll; that goes to the other ship instead.</summary>
    [HarmonyPriority(Priority.Last)]   // after the Joystick plugin has added its stick
    private static void TurnPostfix(CockpitInput __instance)
    {
        if (!_flying || !Mine(__instance) || Board.DockingOwnShip != null)
            return;
        var grid = _seat!.Grid.Entity.Data;
        if (!grid.TryGet<AngularControlData>(out var turn))
            return;
        _turn = Quaternion.Inverse(_seat.Data.GetRelativeTransform().Orientation) * turn.TargetAngularVelocity;
        _turnAt = Environment.TickCount64;
        if (turn.TargetAngularVelocity.LengthSquared() > 0)
        {
            turn.TargetAngularVelocity = Vector3.Zero;
            grid.Set(turn);
        }
    }

    private static bool PassOn(CockpitInput handler, Command what, int value = 0)
    {
        if (!_flying || !Mine(handler))
            return true;
        Board.ToServer.Enqueue(new ServerCommand(what, 0, value));
        return false;
    }

    private static bool DampenersPrefix(CockpitInput __instance) => PassOn(__instance, Command.ToggleDampeners);
    private static bool LightsPrefix(CockpitInput __instance) => PassOn(__instance, Command.ToggleLights);
    private static bool ParkingPrefix(CockpitInput __instance) => PassOn(__instance, Command.ToggleParking);
    private static bool BoostPrefix(CockpitInput __instance, ControlActivation activation) =>
        activation == ControlActivation.Start ? PassOn(__instance, Command.Boost, 1)
        : activation is ControlActivation.End or ControlActivation.Cancel ? PassOn(__instance, Command.Boost)
        : true;

    // ------------------------------------------------------------------ cameras

    private static void Look(Session client, PlayerControllerComponent? player)
    {
        while (Board.ToCamera.TryDequeue(out var wanted))
        {
            _camera = null;
            _lookAt = Environment.TickCount64;
            Zoom = 1;
            _remoteView = false;
            Board.Viewing = wanted;
            Log.Write(wanted == null ? "View: cockpit." : $"View: '{wanted.Name}'{(Board.Flight is { } f ? $", flying '{f.Ship}'" : "")}.");
        }
        if (Board.Viewing is not { } view)
        {
            StopLooking();
            return;
        }
        if (_seat == null)
        {
            Leave(null);
            return;
        }
        // The lists leave out cameras that are off, broken or out of reach. A new choice gets a moment to show up in them.
        bool remote = Board.Flight?.Cameras.Any(c => c.Id == view.Id) == true;
        _remoteView |= remote;
        if (!remote && Environment.TickCount64 - _lookAt > 1500 && !Board.OwnCameras.Any(c => c.Id == view.Id))
        {
            Leave(_remoteView && Board.Flight == null ? null : $"{view.Name}: no picture");   // released: that has been said already
            return;
        }
        if (_camera?.Entity.CompositionData == null || _camera.Grid == null)
        {
            _camera = null;
            double nearest = 2000;
            foreach (var e in client.GetEntitiesOfType<PowerableBlockComponent>())
                if (e.TryGet<PowerableBlockComponent>() is { } b && ServerSide.Matches(b, view.Key, out double d) && d < nearest)
                    (_camera, nearest) = (b, d);
            if (_camera == null)
            {
                Leave($"{view.Name}: no picture, it is too far away");
                return;
            }
        }
        var render = player?.CameraSystem?.RenderCameraEntity?.TryGet<CameraComponent>();
        if (!ReferenceEquals(render, _render))
        {
            StopLooking();
            _render = render;
        }
        float zoom = Zoom;
        if (_render != null && zoom != _zoomShown)
        {
            _zoomShown = zoom;
            if (zoom <= 1)
                _render.ResetCustomFOV();
            else
                _render.SetCustomFOV((float)_defaultFov!.GetValue(_render)! / zoom, 1 / zoom);
        }
    }

    private static void Leave(string? why)
    {
        Log.Write($"View: cockpit{(why == null ? "" : " - " + why)}.");
        Board.Viewing = null;
        _camera = null;
        if (why != null)
            Board.Messages.Enqueue(why);
        StopLooking();
    }

    /// <summary>Puts the game's own view back.</summary>
    private static void StopLooking()
    {
        _camera = null;
        if (_render?.Entity.CompositionData != null)
        {
            if (_zoomShown != 1)
                _render.ResetCustomFOV();
            if (_replaced && Same(_render.Data.GetWorldTransform(), _ours))
                _render.Data.SetWorldTransform(in _original);
        }
        _zoomShown = 1;
        _replaced = false;
        _render = null;
    }

    private static bool Same(in WorldTransform a, in WorldTransform b) => a.Position == b.Position && a.Orientation == b.Orientation;

    /// <summary>The last moment before the picture is drawn: the view is moved to the camera block. The block looks out of
    /// its back (+Z), so the view is the block turned half round.</summary>
    private static void CameraPrefix(CameraComponent __instance)
    {
        if (_camera is not { } camera || !ReferenceEquals(__instance, _render) || camera.Entity.CompositionData == null)
            return;
        var now = __instance.Data.GetWorldTransform();
        if (!_replaced || !Same(now, _ours))
            _original = now;
        var block = camera.Data.GetWorldTransform();
        var turned = Quaternion.Normalize(block.Orientation * Quaternion.CreateFromAxisAngle(Vector3.Up, MathF.PI));
        _ours = new WorldTransform(block.Position + (Vector3D)(turned.GetForward()) * LensAhead, turned);
        __instance.Data.SetWorldTransform(in _ours);
        _ours = __instance.Data.GetWorldTransform();
        _replaced = true;
    }

    /// <summary>Escape: back to the cockpit view first, and only then the menu.</summary>
    private static bool MenuPrefix()
    {
        if (Board.Viewing == null || _seat == null)
            return true;
        Board.ToCamera.Enqueue(null);
        return false;
    }

    /// <summary>The next picture: cockpit, then each camera in turn. While flying another ship, that ship's cameras.</summary>
    public static void NextCamera()
    {
        var list = Board.Flight?.Cameras ?? Board.OwnCameras;
        if (list.Count == 0)
        {
            Board.Messages.Enqueue(Board.Flight != null ? "That ship has no working camera" : "This ship has no working camera");
            return;
        }
        int at = -1;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Id == Board.Viewing?.Id)
                at = i;
        Board.ToCamera.Enqueue(at + 1 < list.Count ? list[at + 1] : null);
    }
}
