using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.VRage.DCS.Scenes;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// The plugin's features and every game hook/member each one needs. SE2Core checks everything exists before
/// patching, then patches only complete features (one ON/OFF log line each).
///
///   Blocks   - the four blocks, added to the game's world definitions as they load.
///   Settings - their settings, kept in each block's own saved data.
///   Server   - the server tick: list of blocks, commands, and the action relays' radio.
///   Client   - the client tick: which seat the player is in, and what it does with the stick.
///   Remote   - remote control: taking the stick from the player's ship and giving it to another.
///   Traffic  - Traffic Control flying ships to a dock.
///   Camera   - looking through a camera, and Escape to stop.
///   Toolbars - our blocks' own entries on toolbars and in lists of actions.
///   Panel    - our blocks' settings on the terminal's Control page.
///   Tab      - the terminal's Remote Control page.
///   Hud      - the lines on screen and the two keys.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Blocks = null!, Settings = null!, Server = null!, Client = null!, Remote = null!, Traffic = null!, Camera = null!,
        Toolbars = null!, Panel = null!, Tab = null!, Hud = null!;

    public static void Declare()
    {
        Blocks = Feature.Define("Camera, Remote Control, Action Relay and Traffic Control blocks", Game.Blocks.Declare);
        Settings = Feature.Define("Settings kept with saves", SettingsStore.Declare, Blocks);
        Server = Feature.Define("Action relays", f => f.Prefix(typeof(Scene), "Tick", typeof(Hooks), nameof(SceneTickPrefix)), Blocks);
        Client = Feature.Define("The player's seat", ClientSide.DeclareSeat, Server);
        Remote = Feature.Define("Remote control", f =>
        {
            RemotePilot.Declare(f);
            ClientSide.DeclareControls(f);
        }, Client);
        Traffic = Feature.Define("Traffic control", _ => { }, Remote);
        Camera = Feature.Define("Viewing through cameras", ClientSide.DeclareCamera, Remote);
        Toolbars = Feature.Define("Toolbar actions", ToolbarActions.Declare, Server);
        Panel = Feature.Define("Block settings on the Control page", f => f.Postfix(typeof(BlockControlsScreen), ".ctor", typeof(Hooks), nameof(BlockControlsPostfix)), Server);
        Tab = Feature.Define("Remote Control page in the terminal", RemoteTab.Declare, Remote);
        Hud = Feature.Define("HUD and keys", _ => { }, Client);
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        if (Sessions.Server == null)
            Server.Run(ServerSide.Forget);
        if (Sessions.Client == null)
            Client.Run(ClientSide.Forget);
        Hud.Run(Game.Hud.EnsureInstalled);
    }

    /// <summary>Every scene tick (client, server and others). Must stay cheap for scenes that aren't ours.</summary>
    private static void SceneTickPrefix(Scene __instance)
    {
        var server = Sessions.Server;
        if (server != null && ReferenceEquals(__instance, server.Scene))
        {
            Server.Run(() => ServerSide.Tick(server));
            return;
        }
        var client = Sessions.Client;
        if (client != null && ReferenceEquals(__instance, client.Scene))
            Client.Run(() => ClientSide.Tick(client));
    }

    private static void BlockControlsPostfix(BlockControlsScreen __instance) => Panel.Run(() => BlockPanel.AddTo(__instance));
}
