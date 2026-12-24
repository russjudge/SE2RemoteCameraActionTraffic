using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2RemoteCameraActionTraffic.Game;

/// <summary>
/// The four blocks: real 0.25 m blocks, added while the game runs. No game file is touched. Their definitions, models
/// and icons sit in Content\ beside this DLL and are merged into the list of world definitions when the game asks for
/// it. A bad entry in that list would stop every world from loading, so if a stock definition they build on is gone they
/// are left out and the log says why. Saves refer to these GUIDs: never change them. (The way in is the Projector's.)
/// </summary>
internal static class Blocks
{
    private const string WorldSet = "World", Mount = "se2rcat", Stem = "6e2b9d41-7c35-4a8f-9d02-51b8e3f7a";

    private const int ServerComposition = 0x04, ClientComposition = 0x05, Block = 0x06, HeardList = 0x0b, EndedList = 0x0c;

    /// <summary>One block: its digit in the GUIDs, its folder in Content\ and what its files are called.</summary>
    private readonly record struct Kind(BlockType Type, int Digit, string Folder, string Prefix);

    private static readonly Kind[] Kinds =
    {
        new(BlockType.Camera, 1, "Camera", "Camera25"),
        new(BlockType.Remote, 2, "Remote", "RemoteControl25"),
        new(BlockType.Relay, 3, "Relay", "ActionRelay25"),
        new(BlockType.Traffic, 4, "Traffic", "TrafficControl25"),
    };

    /// <summary>One definition: its file (after the prefix) and the stock template it extends, or its type if it extends none.</summary>
    private readonly record struct Entry(int Id, string Suffix, string? Parent, Type? Type = null);

    private static readonly Entry[] Common =
    {
        new(0x01, ".def", "e90997d9-6c5d-4493-ba8b-8bda08151bed"),
        new(0x02, "_Server.def", "1fa87190-7256-4125-9fda-29ce92b98f86"),
        new(0x03, "_Client.def", "57ffe0a6-678c-4090-afc8-b344b970f474"),
        new(ServerComposition, "_ServerComposition.def", "d6b1a072-ef93-47fe-836d-165b00dac2dc"),
        new(ClientComposition, "_ClientComposition.def", "5931874e-15e7-4b21-aee9-68a125b76778"),
        new(Block, "_PowerableBlockDefinition.def", "794c5233-6a1c-4932-b37c-03a0e539d069"),
        new(0x07, "_BlockModelDefinition.def", "f104e970-bdcc-4a09-892d-8cc96e039998"),
        new(0x08, "_CubeBlockRecipeDefinition.def", "eef8dd23-6600-4fc8-bebb-3c50d3d34e37"),
        new(0x09, "_BlockKindDefinition.def", null, typeof(BlockKindDefinition)),
        new(0x0a, "_BlockGroupDefinition.def", null, typeof(BlockGroupDefinition)),
    };

    /// <summary>The Action Relay's two lists of actions.</summary>
    private static readonly Entry[] RelayOnly =
    {
        new(HeardList, "_HeardToolbarDefinition.def", null, typeof(BlockToolbarServerDefinition)),
        new(EndedList, "_EndedToolbarDefinition.def", null, typeof(BlockToolbarServerDefinition)),
    };

    /// <summary>Stock world definitions our files point at.</summary>
    private static readonly string[] Needs =
    {
        "3dca2cf9-e9b5-4df4-99ed-f7d12f2fce7b", // density: hollow
        "30e09afc-4437-49fe-aff5-54553d05d3c4", // recipe efficiency
        "bcded093-f5c0-4997-af3a-a6fbd853ad66", // resource: electricity
        "ea688c5e-3d20-4a08-a688-0d726a3554e4", // the Control Panel's sparks and sounds
        "2b1fbba1-2cf7-46b4-b1fa-4270eee6be44", // build menu: Automation > Controllers
        "b15d441f-88d0-4722-a377-7adfd75579e7", // dummy type: terminal
        "e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a", // dummy type: particles
        "4050183d-1340-4643-b8b9-124981f2121d", // construction stage materials
        "03a61f23-40d5-48bf-9fed-f9df6540fdf3",
        "3df97616-e714-4ddc-baa6-d8fa2df800ce", // item: electronic parts
        "f882a509-434f-4d05-ad2d-41491f6591b5", // item: glass
        "13fe6b89-4d27-4291-88c0-d0ba06065fa0", // item: motor
        "089240e7-2ad9-4ec9-adef-cceeda83666e", // item: power cell
        "e1f56096-b043-4f8e-aca0-40423c54b603", // item: wire
        "824e331b-a798-479e-9276-5d35dc02df35", // item: construction component
        "292eba9e-e5f8-4951-8038-e476a677b584", // item: steel plate
    };

    private static readonly Dictionary<Guid, BlockType> ById = Kinds.ToDictionary(k => Ours(k, Block), k => k.Type);
    private static readonly Dictionary<Guid, BlockType> ByComposition = Kinds
        .SelectMany(k => new[] { (Id: Ours(k, ServerComposition), k.Type), (Id: Ours(k, ClientComposition), k.Type) }).ToDictionary(x => x.Id, x => x.Type);

    private static readonly object Gate = new();
    private static MethodBase? _fileHandle;
    private static PropertyInfo? _nativeFiles;
    private static FieldInfo? _mountedLists, _locatorList;

    private static Guid Ours(Kind k, int id) => new($"{Stem}{k.Digit:x}{id:x2}");
    private static string Root => Path.Combine(Path.GetDirectoryName(typeof(Blocks).Assembly.Location) ?? AppContext.BaseDirectory, "Content");
    private static IEnumerable<Entry> DefinitionsOf(Kind k) => k.Type == BlockType.Relay ? Common.Concat(RelayOnly) : Common;

    private static IEnumerable<(int Id, string File)> FilesOf(Kind k) =>
        DefinitionsOf(k).Select(d => (d.Id, k.Prefix + d.Suffix)).Concat(new[]
        {
            (0x10, $"Models/{k.Prefix}.vrm"),
            (0x11, $"Models/{k.Prefix}_Fractured.vrm"),
            (0x12, $"Models/{k.Prefix}_Deformed.vrm"),
            (0x13, $"{k.Prefix}_Icon.png"),
        });

    /// <summary>Which of ours a placed block is, by its Definition.Guid.</summary>
    public static BlockType? TypeOf(Guid? block) => block is Guid g && ById.TryGetValue(g, out var t) ? t : null;

    /// <summary>Which of ours an entity composition (server's or client's) belongs to.</summary>
    public static BlockType? TypeOf(EntityCompositeDefinition? composition) => composition != null && ByComposition.TryGetValue(composition.Guid, out var t) ? t : null;

    public static readonly Guid HeardListId = Ours(Kinds[2], HeardList), EndedListId = Ours(Kinds[2], EndedList);

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(ProjectBasedDefinitionSetManagerComponent), "GetDefinitionLocator", typeof(Blocks), nameof(LocatorPostfix));
        f.Postfix("Keen.Game2.Simulation.GameSystems.Progression.ProgressionSessionComponent", "IsBlockUnlocked", typeof(Blocks), nameof(UnlockedPostfix));
        _mountedLists = f.NeedField(typeof(ProjectBasedDefinitionSetManagerComponent), "_mountedLists");
        _fileHandle = f.NeedMethod(typeof(FileHandle), "CreateNormalizedFileHandle", new[] { typeof(RootPath), typeof(string) });
        _nativeFiles = f.NeedProperty("Keen.VRage.Library.Filesystem.NativeFileSystem", "Instance");
        _locatorList = typeof(DefinitionListLocator).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).FirstOrDefault(x => x.FieldType == typeof(DefinitionList));
        f.Need("the list inside DefinitionListLocator", () => _locatorList != null);
        foreach (var k in Kinds)
            foreach (var (_, name) in FilesOf(k))
                f.Need($"file Content\\{k.Folder}\\{name}", () => File.Exists(Path.Combine(Root, k.Folder, name)));
    }

    /// <summary>Runs after every other plugin's patch and adds to their result: some start again from the stock list,
    /// which would drop these blocks if they came later.</summary>
    [HarmonyPriority(Priority.Last)]
    private static void LocatorPostfix(string setName, ProjectBasedDefinitionSetManagerComponent __instance, ref IDefinitionObjectBuilderLocator __result)
    {
        if (setName != WorldSet)
            return;
        var before = __result;
        __result = Hooks.Blocks.Run(() => { lock (Gate) return WithOurs(__instance, before) ?? before; }, before);
    }

    /// <summary>In survival the blocks need no research, like the Control Panel.</summary>
    private static void UnlockedPostfix(EntityCompositeDefinition block, ref bool __result)
    {
        if (!__result && TypeOf(block) != null)
            __result = true;
    }

    private static IDefinitionObjectBuilderLocator? WithOurs(ProjectBasedDefinitionSetManagerComponent manager, IDefinitionObjectBuilderLocator before)
    {
        var world = before is DefinitionListLocator l
            ? (DefinitionList)_locatorList!.GetValue(l)!
            : ((Dictionary<string, DefinitionList>)_mountedLists!.GetValue(manager)!)[WorldSet];
        var known = world.Definitions;
        var missing = Needs.Concat(Common.Where(d => d.Parent != null).Select(d => d.Parent!)).Where(g => !known.ContainsKey(Guid.Parse(g))).ToList();
        if (missing.Count > 0)
        {
            Log.Write($"The blocks are left out: this game build no longer has {string.Join(", ", missing)}.");
            return null;
        }
        if (ById.Keys.Any(known.ContainsKey))
            return null; // already in the list

        RegisterFiles();
        var entries = new List<DefinitionLoadingData>();
        foreach (var k in Kinds)
            foreach (var d in DefinitionsOf(k))
                entries.Add(d.Parent == null
                    ? new DefinitionLoadingData(Ours(k, d.Id), d.Type!)
                    : new DefinitionLoadingData(Ours(k, d.Id), known[Guid.Parse(d.Parent)].Type, PartialDefinitionKind.Copy, Guid.Parse(d.Parent)));
        // Ours are more copies of the stock templates, and each template has to list all of them as such.
        foreach (var d in Common.Where(d => d.Parent != null))
        {
            var parent = known[Guid.Parse(d.Parent!)];
            entries.Add(new DefinitionLoadingData(parent.Guid, parent.Type, [], [.. Kinds.Select(k => Ours(k, d.Id))], parent.PartialKind, parent.BaseGuid, parent.Flags));
        }
        var merged = world.MergeWith(new DefinitionList(entries.ToArray()), out _);
        Log.Write($"Camera, Remote Control, Action Relay and Traffic Control added to the world's blocks ({known.Count} -> {merged.Definitions.Count} definitions).");
        return new DefinitionListLocator(merged);
    }

    /// <summary>Makes the blocks' folder readable through the game's own file system and names each file's GUID.</summary>
    private static void RegisterFiles()
    {
        var content = ContentStorageManager.Instance;
        var cache = Singleton<FileSystem>.Instance.ContentCache;
        if (!content.FileExists(Path.Combine(Mount, Kinds[0].Folder, Kinds[0].Prefix + ".def")))
            content.MountPath(Mount, new LocalFileReader(Root, (IFileReader)_nativeFiles!.GetValue(null)!), ignoreCaches: true);
        foreach (var k in Kinds)
            foreach (var (id, file) in FilesOf(k))
            {
                Guid guid = Ours(k, id);
                var handle = new ResourceHandle(in guid);
                if (!cache.TryTranslateResourceHandle(handle, out _))
                    cache.SetMapping(handle, (FileHandle)_fileHandle!.Invoke(null, new object[] { RootPath.Content, Path.Combine(Mount, k.Folder, file) })!);
            }
    }
}
