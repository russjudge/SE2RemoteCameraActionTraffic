using System.Text;
using System.Text.Json;

namespace SE2RemoteCameraActionTraffic;

/// <summary>
/// What the player sets on one of the four blocks, beyond what the game keeps itself (name, on/off, and the relay's two
/// lists of actions). Stored with the block: see Game\SettingsStore.
/// </summary>
public sealed record BlockSettings
{
    public const int FirstChannel = 1, LastChannel = 256;

    /// <summary>Action Relay and Traffic Control: the radio channel.</summary>
    public int Channel { get; init; } = FirstChannel;
    /// <summary>Action Relay: sending all the time.</summary>
    public bool Sending { get; init; }
    /// <summary>Action Relay: it was hearing a signal when last looked at, so loading a world doesn't run its actions again.</summary>
    public bool Hearing { get; init; }
    /// <summary>Remote Control: somebody was flying this ship with it. A ship saved like that comes back with its stick still held.</summary>
    public bool Flown { get; init; }

    public static int Clamp(int channel) => Math.Clamp(channel, FirstChannel, LastChannel);

    /// <summary>Marks where a block's name ends and its settings begin. Never typed, never shown.</summary>
    private const string Mark = "\u2063\u2063R1:";

    public static string Append(string? name, BlockSettings s) =>
        Strip(name) + Mark + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(s));

    public static string Strip(string? name)
    {
        name ??= "";
        int at = name.IndexOf(Mark, StringComparison.Ordinal);
        return at < 0 ? name : name[..at];
    }

    /// <summary>Null when the name carries no settings, or ones that can't be read.</summary>
    public static BlockSettings? Read(string? name)
    {
        int at = name?.IndexOf(Mark, StringComparison.Ordinal) ?? -1;
        if (at < 0)
            return null;
        try
        {
            var s = JsonSerializer.Deserialize<BlockSettings>(Encoding.UTF8.GetString(Convert.FromBase64String(name![(at + Mark.Length)..])));
            return s == null ? null : s with { Channel = Clamp(s.Channel) };
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }
}
