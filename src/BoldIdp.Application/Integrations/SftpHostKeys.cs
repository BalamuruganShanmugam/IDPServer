using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions;

namespace BoldIdp.Application.Integrations;

/// <summary>
/// The host key of an SFTP destination: how it is kept in the configuration and when a server is refused. The key is public. It is
/// "SHA256:..." as ssh-keygen prints it.
/// </summary>
public static class SftpHostKeys
{
    public const string ConfigKey = "hostKeyFingerprint";

    /// <summary>"true" while nobody confirmed a key that the server recorded by itself.</summary>
    public const string RecordedKey = "hostKeyRecordedAutomatically";

    /// <summary>
    /// Null when the server may be trusted: its key is the saved one, or there is none yet and this is the first connection of a saved
    /// destination. Otherwise why it is refused; nothing secret has been sent at that point.
    /// </summary>
    public static (SftpHostKeyStatus Status, string Message)? Problem(SftpTarget target, string presented)
    {
        ArgumentNullException.ThrowIfNull(target);
        var saved = target.HostKey?.Trim().TrimEnd('=');
        if (string.IsNullOrEmpty(saved))
            return target.RecordFirstHostKey ? null : (SftpHostKeyStatus.Unknown,
                $"The server's host key is {presented}. Check it with the owner of the server and accept it. The password or key was not sent.");
        return string.Equals(saved, presented.TrimEnd('='), StringComparison.Ordinal) ? null : (SftpHostKeyStatus.Changed,
            $"The server is not the one that was accepted: its host key is now {presented} and the saved one is {target.HostKey}. Nothing was sent. " +
            "If the server was changed on purpose, edit the destination, test the connection and accept the new key.");
    }

    public static bool HasKey(string configurationJson) => Text(Parse(configurationJson), ConfigKey).Length > 0;

    /// <summary>
    /// The configuration being saved, with the saved key when it has none and the server is the same (an older client, or a key recorded
    /// while the edit was open). The second value says whether the server is the same.
    /// </summary>
    public static (string ConfigurationJson, bool SameServer) KeepSaved(string incoming, string stored)
    {
        if (Parse(incoming) is not { } target || Parse(stored) is not { } source) return (incoming, false);
        var same = string.Equals(Text(target, "host"), Text(source, "host"), StringComparison.OrdinalIgnoreCase) && Port(target) == Port(source);
        if (!same || Text(target, ConfigKey).Length > 0 || Text(source, ConfigKey) is not { Length: > 0 } key) return (incoming, same);
        target[ConfigKey] = key;
        if (Text(source, RecordedKey) == "true") target[RecordedKey] = "true";
        return (target.ToJsonString(), true);
    }

    /// <summary>The configuration with a key that was seen at the first connection and that a person still has to confirm.</summary>
    public static string Record(string configurationJson, string hostKey)
    {
        var config = Parse(configurationJson) ?? new JsonObject();
        config[ConfigKey] = hostKey;
        config[RecordedKey] = "true";
        return config.ToJsonString();
    }

    /// <summary>What a save did to the key, for the audit log; null when nothing.</summary>
    public static string? Describe(string before, string after)
    {
        var (old, now) = (Parse(before), Parse(after));
        var (oldKey, newKey) = (Text(old, ConfigKey), Text(now, ConfigKey));
        if (oldKey != newKey) return $"host key {(oldKey.Length > 0 ? $"changed from {oldKey} to" : "set to")} {newKey}";
        return newKey.Length > 0 && Text(old, RecordedKey) == "true" && Text(now, RecordedKey) != "true" ? $"host key {newKey} confirmed" : null;
    }

    private static string Port(JsonObject config) => Text(config, "port") is { Length: > 0 } port ? port : "22";

    private static string Text(JsonObject? config, string name) => config?[name] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s.Trim(),
        JsonValue v => v.ToJsonString(),
        _ => string.Empty,
    };

    private static JsonObject? Parse(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
