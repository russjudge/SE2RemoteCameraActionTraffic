using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Library.Localization;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// Keeps each block's settings in the block's own saved data, behind its name. When the game writes one of our blocks (a
/// save, autosave, copy or blueprint) the settings go on the end of the name; when it makes one from saved data they are
/// taken off again, so nobody ever sees them. That way they always belong to the right save and the right block.
/// </summary>
internal static class SettingsStore
{
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, BlockSettings> Table = new();
    private static readonly BlockSettings Fresh = new();
    private static FieldInfo? _name;

    public static void Declare(Feature f)
    {
        var ob = new[] { typeof(FunctionalBlockObjectBuilder) };
        f.Postfix(typeof(FunctionalBlockComponent), "Init", typeof(SettingsStore), nameof(InitPostfix), args: ob);
        f.Postfix(typeof(FunctionalBlockComponent), "Serialize", typeof(SettingsStore), nameof(SerializePostfix), args: ob);
        _name = f.NeedField(typeof(FunctionalBlockComponent), "_displayName");
    }

    public static BlockSettings Of(FunctionalBlockComponent block) => Table.TryGetValue(block, out var s) ? s : Fresh;

    public static void Set(FunctionalBlockComponent block, BlockSettings s) => Table.AddOrUpdate(block, s);

    private static bool IsOurs(FunctionalBlockComponent block) => Blocks.TypeOf(block.Definition?.Guid) != null;

    private static void InitPostfix(FunctionalBlockComponent __instance)
    {
        if (!IsOurs(__instance))
            return;
        string raw = ((LocalizableText)_name!.GetValue(__instance)!).RawText;
        string plain = BlockSettings.Strip(raw);
        if (BlockSettings.Read(raw) is { } s)
            Set(__instance, s);
        if (plain != raw)
            _name.SetValue(__instance, string.IsNullOrWhiteSpace(plain) ? __instance.Definition.LocalizableBlockTypeDisplayName : new LocalizableText(plain));
    }

    private static void SerializePostfix(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder objectBuilder)
    {
        if (IsOurs(__instance) && Table.TryGetValue(__instance, out var s))
            objectBuilder.DisplayName = new LocalizableText(BlockSettings.Append(objectBuilder.DisplayName.RawText, s));
    }
}
