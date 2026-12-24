using System.Collections.Concurrent;
using Keen.VRage.Library.Mathematics;

namespace SE2RemoteCameraActionTraffic;

public enum BlockType { Camera, Remote, Relay, Traffic }

/// <summary>Points at a block in either copy of the world (the client and the server have their own entities and share no
/// id): what it is, its cell on its grid, and where it is, which tells apart ships that are copies of each other.</summary>
public sealed record BlockKey(Guid Definition, Vector3I Cell, Vector3D Position);

/// <summary>One of our blocks as the screens show it. Published by the server tick.</summary>
public sealed record BlockView(int Id, BlockType Type, string Name, string Ship, BlockKey Key, bool Working, BlockSettings Settings, string Status, bool Active);

public sealed record CameraView(int Id, string Name, bool Working, BlockKey Key);

/// <summary>A ship that can be flown from where the player sits.</summary>
public sealed record RemoteShip(int Id, string Ship, string Block, double Distance, string? Problem, IReadOnlyList<CameraView> Cameras);

/// <summary>The ship being flown by remote control.</summary>
public sealed record RemoteFlight(int Id, string Ship, double Distance, double Speed, bool Dampeners, IReadOnlyList<CameraView> Cameras, int DeadCameras);

/// <summary>What the pilot is doing with the controls, as seen from the seat: +X right, +Y up, +Z back; turn in rad/s about those axes.</summary>
public sealed record Stick(Vector3 Move, Vector3 Turn, long At);

public enum Command
{
    SetChannel, Pulse, SetSending,      // Action Relay (channel: Traffic Control too)
    StartRemote, StopRemote,            // Id = the Remote Control block
    ToggleDampeners, ToggleLights, ToggleParking, Boost,   // passed on to the ship flown by remote
    CancelDocking,                      // Id = a Traffic Control block, or 0 for the ship the player sits in
}

public sealed record ServerCommand(Command What, int Id = 0, int Value = 0);

/// <summary>Which of our blocks the one selected on the Control page is.</summary>
public sealed record FoundBlock(object Key, int Id);

/// <summary>Where the threads meet: immutable snapshots one way, queues of commands the other.</summary>
public static class Board
{
    // ---- written by the server tick
    public static volatile IReadOnlyList<BlockView> Blocks = Array.Empty<BlockView>();
    public static volatile IReadOnlyList<RemoteShip> Ships = Array.Empty<RemoteShip>();
    /// <summary>Why the list of ships is empty, when there is a reason.</summary>
    public static volatile string ShipsNote = "";
    public static volatile IReadOnlyList<CameraView> OwnCameras = Array.Empty<CameraView>();
    public static volatile RemoteFlight? Flight;
    /// <summary>Traffic control is flying the ship the player sits in: what it is doing.</summary>
    public static volatile string? DockingOwnShip;
    public static volatile FoundBlock? Found;
    /// <summary>The camera being looked through can't be reached any more.</summary>
    public static volatile string? CameraLost;

    // ---- written by the client tick
    /// <summary>The cockpit or control station the player sits in.</summary>
    public static volatile BlockKey? Seat;
    public static volatile Stick? Stick;
    /// <summary>The camera being looked through (its id), if any.</summary>
    public static volatile CameraView? Viewing;

    // ---- written by the UI
    public static volatile object? Selected;
    /// <summary>A text box of ours has the keyboard: our keys must not act.</summary>
    public static volatile bool Typing;

    public static readonly ConcurrentQueue<ServerCommand> ToServer = new();
    /// <summary>Cameras to look through; null = back to the cockpit view.</summary>
    public static readonly ConcurrentQueue<CameraView?> ToCamera = new();
    /// <summary>Short messages for the player, shown for a few seconds.</summary>
    public static readonly ConcurrentQueue<string> Messages = new();

    public static void Forget()
    {
        Blocks = Array.Empty<BlockView>();
        Ships = Array.Empty<RemoteShip>();
        OwnCameras = Array.Empty<CameraView>();
        ShipsNote = "";
        Flight = null;
        DockingOwnShip = null;
        Found = null;
        CameraLost = null;
        ToServer.Clear();
    }
}
