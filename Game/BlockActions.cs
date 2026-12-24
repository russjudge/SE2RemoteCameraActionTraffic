using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Toolbars.Actions;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.UI.PropertyInspector;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// What our blocks offer on toolbars, next to the game's own on/off. The game saves a toolbar slot as "member so-and-so
/// of type so-and-so"; these are the members it names. Saves refer to them: never rename one. They do nothing
/// themselves, see <see cref="ToolbarActions"/>.
/// </summary>
public static class BlockActions
{
    [Label("View through camera"), ActionIcon("ActionIconTool")]
    public static void ViewCamera() { }

    [Label("Send signal once (1 second)"), ActionIcon("ActionIconButton")]
    public static void SendOnce() { }

    [Label("Send signal continuously"), ActionIcon("ActionIconEnabled")]
    public static bool Sending { get; set; }

    [Label("Channel (1-256)"), ActionIcon("ActionIconText")]
    public static int Channel { get; set; } = 1;
}

/// <summary>
/// Makes the game's toolbars offer and run <see cref="BlockActions"/>. The slots are the game's own types, so toolbars
/// are saved by the game itself; but it looks such members up among its own block pages, where ours can't be. So for
/// slots that name our type the member is filled in, and running one comes here.
/// </summary>
internal static class ToolbarActions
{
    private static readonly string OurType = typeof(BlockActions).FullName!;
    private static FieldInfo? _type, _button, _toggle, _set;

    public static void Declare(Feature f)
    {
        _type = f.NeedField(typeof(DetailModelToolbarActionBase), "_detailModel");
        _button = f.NeedField(typeof(DetailModelButtonToolbarAction), "_method");
        _toggle = f.NeedField(typeof(DetailModelToggleToolbarAction), "_property");
        _set = f.NeedField(typeof(DetailModelSetToolbarAction), "_property");
        var hooks = typeof(ToolbarActions);
        f.Postfix(typeof(StreamedControlPanelSessionComponent), "GetAvailableActions", hooks, nameof(AvailablePostfix),
            pick: m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(EntityCompositeDefinition));
        foreach (string member in new[] { "get_Valid", "get_Label", "get_IconId", "get_Method", "Equals" })
            f.Prefix(typeof(DetailModelButtonToolbarAction), member, hooks, nameof(FillPrefix), pick: Declared);
        foreach (string member in new[] { "get_Valid", "get_Label", "get_IconId", "get_Property", "Equals" })
        {
            f.Prefix(typeof(DetailModelToggleToolbarAction), member, hooks, nameof(FillPrefix), pick: Declared);
            f.Prefix(typeof(DetailModelSetToolbarAction), member, hooks, nameof(FillPrefix), pick: Declared);
        }
        f.Prefix(typeof(DetailModelSetToolbarAction), "get_ParameterUnit", hooks, nameof(FillPrefix));
        f.Prefix(typeof(DetailModelButtonToolbarAction), "TryRun", hooks, nameof(RunPrefix));
        f.Prefix(typeof(DetailModelToggleToolbarAction), "TryRun", hooks, nameof(RunPrefix));
        f.Prefix(typeof(DetailModelSetToolbarAction), "TryRun", hooks, nameof(RunPrefix));
    }

    /// <summary>Of the two Equals the one about toolbar actions, not object's.</summary>
    private static bool Declared(MethodBase m) => m.GetParameters() is var p && (p.Length == 0 || p[0].ParameterType == typeof(IToolbarAction));

    private static MethodInfo Button(string name) => typeof(BlockActions).GetMethod(name)!;
    private static PropertyInfo Value(string name) => typeof(BlockActions).GetProperty(name)!;

    private static void AvailablePostfix(EntityCompositeDefinition block, List<IToolbarAction> __result)
    {
        switch (Blocks.TypeOf(block))
        {
            case BlockType.Camera:
                __result.Add(new DetailModelButtonToolbarAction(Button(nameof(BlockActions.ViewCamera))));
                break;
            case BlockType.Relay:
                __result.Add(new DetailModelButtonToolbarAction(Button(nameof(BlockActions.SendOnce))));
                __result.Add(new DetailModelToggleToolbarAction(Value(nameof(BlockActions.Sending))));
                __result.Add(new DetailModelSetToolbarAction(Value(nameof(BlockActions.Sending)), true));
                __result.Add(new DetailModelSetToolbarAction(Value(nameof(BlockActions.Channel)), 1));
                break;
            case BlockType.Traffic:
                __result.Add(new DetailModelSetToolbarAction(Value(nameof(BlockActions.Channel)), 1));
                break;
        }
    }

    private static bool IsOurs(DetailModelToolbarActionBase action) => action.DetailModelType == OurType;

    private static void FillPrefix(DetailModelToolbarActionBase __instance)
    {
        if (IsOurs(__instance))
            Fill(__instance);
    }

    private static void Fill(DetailModelToolbarActionBase action)
    {
        if (_type!.GetValue(action) == null)
            _type.SetValue(action, typeof(BlockActions));
        var (field, member) = action switch
        {
            DetailModelButtonToolbarAction b => (_button!, (MemberInfo?)typeof(BlockActions).GetMethod(b.MethodName)),
            DetailModelToggleToolbarAction t => (_toggle!, typeof(BlockActions).GetProperty(t.PropertyName)),
            DetailModelSetToolbarAction s => (_set!, typeof(BlockActions).GetProperty(s.PropertyName)),
            _ => (null, null),
        };
        if (field != null && member != null && field.GetValue(action) == null)
            field.SetValue(action, member);
    }

    /// <summary>Server: a slot with one of ours was used, on a cockpit's toolbar or in some block's list of actions.</summary>
    private static bool RunPrefix(DetailModelToolbarActionBase __instance, BlockToolbarServerComponent toolbar, Entity block, ref bool __result)
    {
        if (!IsOurs(__instance))
            return true;
        __result = Hooks.Toolbars.Run(() => block.TryGet<PowerableBlockComponent>() is { } b && __instance switch
        {
            DetailModelButtonToolbarAction { MethodName: nameof(BlockActions.ViewCamera) } => ServerSide.ViewCamera(b, toolbar),
            DetailModelButtonToolbarAction { MethodName: nameof(BlockActions.SendOnce) } => ServerSide.Use(b, Command.Pulse, 0),
            DetailModelToggleToolbarAction { PropertyName: nameof(BlockActions.Sending) } => ServerSide.Use(b, Command.SetSending, SettingsStore.Of(b).Sending ? 0 : 1),
            DetailModelSetToolbarAction { PropertyName: nameof(BlockActions.Sending) } s => ServerSide.Use(b, Command.SetSending, s.Value is true ? 1 : 0),
            DetailModelSetToolbarAction { PropertyName: nameof(BlockActions.Channel) } s => ServerSide.Use(b, Command.SetChannel, ToInt(s.Value)),
            _ => false,
        }, false);
        return false;
    }

    private static int ToInt(object? value)
    {
        try { return value == null ? BlockSettings.FirstChannel : (int)Math.Clamp(Convert.ToDouble(value), BlockSettings.FirstChannel, BlockSettings.LastChannel); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return BlockSettings.FirstChannel; }
    }
}
