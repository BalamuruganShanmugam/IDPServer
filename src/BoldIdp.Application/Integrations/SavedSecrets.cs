namespace BoldIdp.Application.Integrations;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Keeps stored passwords, keys and tokens inside the server. Responses carry the connector configuration with every secret blanked and
/// the names of the ones that are saved; a blank secret sent back on save or test means "keep the saved one".
/// References to environment variables ("env:NAME") are names, not secrets, and stay visible. The client sends them back unchanged, so at a
/// changed address the same reference is accepted only when the request says the user chose it again.
/// </summary>
public static partial class SavedSecrets
{
    public const string EnterAgain = "The address or user name changed. Enter the saved password, key or token again.";

    /// <summary>Shown when a saved secret was encrypted with another key than the one the server uses now.</summary>
    public const string Unreadable = "The saved password, key or token cannot be read with the current encryption key. Enter it again.";

    /// <summary>Marks a value that is encrypted in the database.</summary>
    private const string EncryptedPrefix = "enc:v1:";

    private const string Mask = "***";
    private const string Headers = "headers";
    private const string BasicPassword = "basicPass";

    /// <summary>A setting is a secret when its name, without punctuation, ends with one of these (clientSecret, secret_access_key, ...).</summary>
    private static readonly string[] SecretNames =
    [
        "secret", "password", "passwd", "pwd", "basicpass", "passphrase", "privatekey", "apikey", "accesskey", "secretkey", "accountkey",
        "sharedkey", "signingkey", "token", "connectionstring", "authorization", "credential", "credentials",
    ];

    /// <summary>Settings that say where a secret goes and for which user.</summary>
    private static readonly string[] AddressNames = ["host", "hostname", "server", "url", "uri", "endpoint", "address", "authority", "username", "user", "login", "clientid", "accountname"];

    private static readonly string[] UrlTokenNames = ["sig", "signature", "code", "key"];

    /// <summary>Field mappings are keyed by document field names, which may look like secret names.</summary>
    private static readonly string[] MappingNames = ["columnMap", "schemaMappings", "childTables", "fieldMapping", "fieldMappings"];

    /// <summary>The configuration with every stored secret blanked, and the paths of the blanked ones (for example "secret").</summary>
    public static (string ConfigurationJson, IReadOnlyList<string> Saved) Hide(string? configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson)) return ("{}", []);
        // A value that cannot be read cannot be checked for secrets, so it is not returned.
        if (Parse(configurationJson) is not { } root) return ("{}", []);
        var saved = new List<string>();
        Hide(root, string.Empty, saved);
        return saved.Count == 0 ? (configurationJson, saved) : (root.ToJsonString(), saved);
    }

    /// <summary>
    /// <paramref name="incoming"/> with its blank secrets filled from <paramref name="stored"/>, or an error when the address or user
    /// name changed: a saved secret is never sent to a place it was not entered for. Not filled: secrets of another authentication
    /// method, the passphrase or password of a secret that is being replaced, and custom headers that were removed.
    /// </summary>
    public static (string ConfigurationJson, string? Error) Keep(string incoming, string? stored, bool enteredAgain = false)
    {
        if (string.IsNullOrWhiteSpace(stored) || Parse(incoming) is not { } target || Parse(stored) is not { } source) return (incoming, null);
        var changed = RestoreUrls(target, source);
        if (HasMaskedUrl(target)) return (incoming, EnterAgain);
        if (!enteredAgain && UsesSecret(target) && !SameAddress(target, source) && References(target).Intersect(References(source), StringComparer.OrdinalIgnoreCase).Any())
            return (incoming, EnterAgain);
        if (SameAuthentication(target, source))
        {
            // A user name typed for basic authentication is sent as "user:" while the password is left blank.
            if (target is JsonObject basic && Text(basic["secret"]) is { Length: > 0 } sent && sent == $"{Text(basic["basicUser"])}:"
                && IsBlank(basic[BasicPassword]) && source is JsonObject from && IsStoredSecret(from["secret"]))
            {
                basic["secret"] = string.Empty;
                changed = true;
            }

            if (SameAddress(target, source)) changed |= Fill(target, source);
            else if (UsesSecret(target) && Fill(target.DeepClone(), source)) return (incoming, EnterAgain);
        }

        return (changed ? target.ToJsonString() : incoming, null);
    }

    /// <summary>
    /// The configuration as it is written to the database: every secret that <see cref="Hide(string?)"/> would blank is encrypted, all other
    /// settings stay readable. A value that is encrypted already is kept, so this can run again on the same configuration.
    /// </summary>
    public static string Encrypt(string configurationJson, Func<string, string> protect)
    {
        if (string.IsNullOrWhiteSpace(configurationJson) || IsEncrypted(configurationJson)) return configurationJson;
        // A value that cannot be read cannot be checked for secrets, so all of it is encrypted.
        if (Parse(configurationJson) is not { } root) return EncryptedPrefix + protect(configurationJson);
        return Encrypt(root, value => EncryptedPrefix + protect(value.ToJsonString())) ? root.ToJsonString() : configurationJson;
    }

    /// <summary>
    /// The configuration with its secrets decrypted. A secret that cannot be decrypted (another key) stays encrypted: it works again when
    /// the right key is back, and until then <see cref="IsEncrypted"/> keeps it from being sent as if it were the password.
    /// </summary>
    public static string Decrypt(string configurationJson, Func<string, string> unprotect)
    {
        if (string.IsNullOrWhiteSpace(configurationJson) || !configurationJson.Contains(EncryptedPrefix, StringComparison.Ordinal)) return configurationJson;
        if (IsEncrypted(configurationJson)) return Open(configurationJson) ?? configurationJson;
        return Parse(configurationJson) is { } root && Decrypt(root) ? root.ToJsonString() : configurationJson;

        bool Decrypt(JsonNode node)
        {
            var changed = false;
            foreach (var (name, value) in Children(node).ToList())
            {
                if (value is null || IsMapping(name)) continue;
                if (IsHeaders(name) && value is JsonValue && HeaderValues(value) is { } headers)
                {
                    if (!Decrypt(headers)) continue;
                    node.AsObject()[name] = headers.ToJsonString();
                }
                else if (value is JsonValue)
                {
                    if (node is not JsonObject obj || !IsEncrypted(Text(value)) || Open(Text(value)!) is not { } plain) continue;
                    obj[name] = JsonNode.Parse(plain);
                }
                else if (!Decrypt(value)) continue;

                changed = true;
            }

            return changed;
        }

        string? Open(string value)
        {
            try
            {
                return unprotect(value[EncryptedPrefix.Length..]);
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>Whether a value read from a configuration is still encrypted, because it could not be decrypted.</summary>
    public static bool IsEncrypted(string? value) => value?.StartsWith(EncryptedPrefix, StringComparison.Ordinal) == true;

    private static bool Encrypt(JsonNode node, Func<JsonNode, string> protect)
    {
        if (node is JsonArray array) return array.Aggregate(false, (changed, item) => (item is not null && Encrypt(item, protect)) | changed);
        if (node is not JsonObject obj) return false;
        var changed = false;
        foreach (var (name, value) in obj.ToList())
        {
            if (value is null || IsMapping(name)) continue;
            if (IsHeaders(name) && HeaderValues(value) is { } headers)
            {
                var found = false;
                foreach (var (header, headerValue) in headers.ToList())
                {
                    if (!IsStoredSecret(headerValue) || IsEncrypted(Text(headerValue))) continue;
                    headers[header] = protect(headerValue!);
                    found = true;
                }

                if (found && value is JsonValue) obj[name] = headers.ToJsonString();
                changed |= found;
            }
            else if (value is JsonValue)
            {
                if (IsEncrypted(Text(value)) || !IsStoredSecret(value) || !(IsSecretName(name) || IsPrivateKey(value) || MaskUrl(value) is not null)) continue;
                obj[name] = protect(value);
                changed = true;
            }
            else
            {
                changed |= Encrypt(value, protect);
            }
        }

        return changed;
    }

    private static void Hide(JsonNode node, string path, List<string> saved)
    {
        if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
                if (array[i] is { } item) Hide(item, $"{path}{i}.", saved);
            return;
        }

        if (node is not JsonObject obj) return;
        foreach (var (name, value) in obj.ToList())
        {
            if (value is null || IsMapping(name)) continue;
            if (IsHeaders(name) && HeaderValues(value) is { } headers)
            {
                var before = saved.Count;
                foreach (var (header, headerValue) in headers.ToList())
                {
                    if (!IsStoredSecret(headerValue)) continue;
                    headers[header] = string.Empty;
                    saved.Add($"{path}{name}.{header}");
                }

                if (saved.Count > before && value is JsonValue) obj[name] = headers.ToJsonString();
            }
            else if (value is JsonValue)
            {
                if (MaskUrl(value) is { } masked && !IsSecretName(name)) obj[name] = masked;
                else if (IsStoredSecret(value) && (IsSecretName(name) || IsPrivateKey(value))) obj[name] = string.Empty;
                else continue;
                saved.Add(path + name);
            }
            else
            {
                Hide(value, $"{path}{name}.", saved);
            }
        }
    }

    private static bool Fill(JsonNode target, JsonNode source)
    {
        var changed = false;
        if (target is JsonArray targets && source is JsonArray sources && targets.Count == sources.Count)
        {
            for (var i = 0; i < targets.Count; i++)
                if (targets[i] is { } t && sources[i] is { } s) changed |= Fill(t, s);
            return changed;
        }

        if (target is not JsonObject to || source is not JsonObject from) return false;

        var replaced = new[] { "secret", "privateKey" }.Any(name => !IsBlank(to[name]));
        foreach (var (name, value) in from.ToList())
        {
            if (value is null || IsMapping(name)) continue;
            if (IsHeaders(name) && HeaderValues(value) is { } savedHeaders)
            {
                if (to[name] is not { } sentValue || HeaderValues(sentValue) is not { } sentHeaders) continue;
                var filled = false;
                foreach (var (header, headerValue) in savedHeaders)
                {
                    if (!sentHeaders.ContainsKey(header) || !IsBlank(sentHeaders[header]) || !IsStoredSecret(headerValue)) continue;
                    sentHeaders[header] = headerValue!.DeepClone();
                    filled = true;
                }

                if (filled && sentValue is JsonValue) to[name] = sentHeaders.ToJsonString();
                changed |= filled;
            }
            else if (value is JsonValue)
            {
                if (!IsBlank(to[name]) || !IsStoredSecret(value) || !(IsSecretName(name) || IsPrivateKey(value))) continue;
                if (replaced && (name is "passphrase" or BasicPassword)) continue;
                to[name] = value.DeepClone();
                changed = true;
            }
            else if (to[name] is { } child)
            {
                changed |= Fill(child, value);
            }
        }

        return changed;
    }

    /// <summary>A saved password must not be sent as another method's secret (for example an SSH key as a password).</summary>
    private static bool SameAuthentication(JsonNode target, JsonNode source)
    {
        if (target is not JsonObject to || source is not JsonObject from) return true;
        return Same("authType") && Same("authMode");

        bool Same(string name) => Text(to[name]) is not { Length: > 0 } sent || Text(from[name]) is not { Length: > 0 } saved || Family(sent) == Family(saved);
        static string Family(string method) => method.StartsWith("SSH Key", StringComparison.OrdinalIgnoreCase) ? "SSH Key" : method;
    }

    /// <summary>Windows authentication and "None" send no secret, so a leftover one is dropped instead of asked for.</summary>
    private static bool UsesSecret(JsonNode target) =>
        target is not JsonObject obj || (Text(obj["authMode"]) != "windows" && !string.Equals(Text(obj["authType"]), "None", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> References(JsonNode node) => Children(node)
        .Where(x => x.Value is not null && !IsMapping(x.Name))
        .SelectMany(x => x.Value is JsonValue ? (Text(x.Value) is { } text && text.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ? [text.Trim()] : []) : References(x.Value!));

    /// <summary>Whether both configurations connect to the same place as the same user.</summary>
    private static bool SameAddress(JsonNode target, JsonNode source)
    {
        var sent = new Dictionary<string, string>(StringComparer.Ordinal);
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        Collect(target, string.Empty, sent);
        Collect(source, string.Empty, saved);
        return sent.Count == saved.Count && sent.All(x => saved.TryGetValue(x.Key, out var value) && value == x.Value);

        static void Collect(JsonNode node, string path, Dictionary<string, string> into)
        {
            foreach (var (name, value) in Children(node))
            {
                if (value is null || IsMapping(name) || IsHeaders(name)) continue;
                if (value is not JsonValue)
                {
                    Collect(value, $"{path}{name}.", into);
                    continue;
                }

                var plain = Plain(name);
                var text = value.ToString().Trim();
                // A default that is written out is the same address as one that is left out.
                if (text.Length == 0 || (plain == "port" && text == "22") || (plain == "dbtype" && text == "SQL Server")) continue;
                if (plain is "port" or "dbtype" || AddressNames.Any(plain.EndsWith)) into[path + name] = text;
            }
        }
    }

    /// <summary>Puts back URLs that are still exactly as they were shown, with their hidden part.</summary>
    private static bool RestoreUrls(JsonNode target, JsonNode source)
    {
        var changed = false;
        var saved = Children(source).ToDictionary(x => x.Name, x => x.Value);
        foreach (var (name, value) in Children(target).ToList())
        {
            if (value is null || !saved.TryGetValue(name, out var old) || old is null) continue;
            if (value is not JsonValue) changed |= RestoreUrls(value, old);
            else if (target is JsonObject obj && MaskUrl(old) is { } masked && masked == Text(value))
            {
                obj[name] = old.DeepClone();
                changed = true;
            }
        }

        return changed;
    }

    private static bool HasMaskedUrl(JsonNode node) =>
        Children(node).Any(x => x.Value is JsonValue ? Text(x.Value) is { } text && HiddenUrlPart().IsMatch(text) : x.Value is not null && HasMaskedUrl(x.Value));

    /// <summary>The URL with its password and any token in its query hidden, or null when it has none.</summary>
    private static string? MaskUrl(JsonNode value)
    {
        if (Text(value) is not { } text || !text.Contains("://", StringComparison.Ordinal)) return null;
        var masked = UrlPassword().Replace(text, Mask);
        masked = UrlQuery().Replace(masked, m => UrlTokenNames.Contains(m.Groups[2].Value.ToLowerInvariant()) || IsSecretName(m.Groups[2].Value) ? m.Groups[1].Value + Mask : m.Value);
        return masked == text ? null : masked;
    }

    [GeneratedRegex(@"(?<=://[^/?#@:]*:)[^/?#@]+(?=@)", RegexOptions.CultureInvariant)]
    private static partial Regex UrlPassword();

    [GeneratedRegex(@"([?&]([^=&#]+)=)[^&#]+", RegexOptions.CultureInvariant)]
    private static partial Regex UrlQuery();

    [GeneratedRegex(@"://[^/?#@:]*:\*\*\*@|://.*[?&][^=&#]+=\*\*\*(&|#|$)", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenUrlPart();

    private static IEnumerable<(string Name, JsonNode? Value)> Children(JsonNode node) => node switch
    {
        JsonObject obj => obj.Select(x => (x.Key, x.Value)),
        JsonArray array => array.Select((x, i) => (i.ToString(System.Globalization.CultureInfo.InvariantCulture), x)),
        _ => [],
    };

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is { } node and (JsonObject or JsonArray) ? node : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Custom headers are an object, or the same object as JSON text. Any of them can carry a key, so all values are secrets.</summary>
    private static JsonObject? HeaderValues(JsonNode value) =>
        value as JsonObject ?? (Text(value) is { Length: > 0 } text ? Parse(text) as JsonObject : null);

    private static bool IsHeaders(string name) => string.Equals(name, Headers, StringComparison.OrdinalIgnoreCase);

    private static bool IsMapping(string name) => MappingNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static bool IsSecretName(string name) => SecretNames.Any(Plain(name).EndsWith);

    private static string Plain(string name) => new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static bool IsPrivateKey(JsonNode value) => Text(value)?.Contains("PRIVATE KEY-----", StringComparison.Ordinal) == true;

    private static bool IsStoredSecret(JsonNode? value) =>
        value is JsonValue v && v.GetValueKind() is JsonValueKind.String or JsonValueKind.Number
        && !IsBlank(value) && Text(value)?.StartsWith("env:", StringComparison.OrdinalIgnoreCase) != true;

    private static bool IsBlank(JsonNode? value) => value is null || (value.GetValueKind() == JsonValueKind.String && string.IsNullOrEmpty(Text(value)));

    private static string? Text(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
}
