// SPDX-License-Identifier: Apache-2.0
// OSCQuery JSON (https://github.com/Vidvox/OSCQueryProposal): HOST_INFO and the address tree.
using System.Text.Json;
using KineForge.Spatial.Contracts;

namespace KineForge.Vrchat.OscQuery;

public sealed record OscQueryHostInfo(string? Name, string? OscIp, int? OscPort, string OscTransport, IReadOnlyDictionary<string, bool> Extensions)
{
    /// <summary>VRChat names its OSCQuery service "VRChat-Client-" followed by an id. This is how
    /// VRChat identifies itself in HOST_INFO and mDNS (VRChat's own OSCQuery library,
    /// github.com/vrchat-community/vrc-oscquery-lib); the official docs do not spell it out.
    /// It is the only thing that marks an endpoint as VRChat: ports never do.</summary>
    public const string VrchatNamePrefix = "VRChat-Client-";

    public bool IsVrchatClient => Name is not null && Name.StartsWith(VrchatNamePrefix, StringComparison.Ordinal);
    public bool IsUdp => string.Equals(OscTransport, "UDP", StringComparison.OrdinalIgnoreCase);
}

public sealed record OscQueryNode(string FullPath, string? Type, int? Access, string? Description, IReadOnlyDictionary<string, OscQueryNode> Contents, JsonElement? Value);

public static class OscQueryDocuments
{
    public const int MaxDocumentBytes = 4 * 1024 * 1024;
    static readonly JsonDocumentOptions Options = new() { MaxDepth = 128, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static OscQueryHostInfo ParseHostInfo(string json)
    {
        using var doc = JsonDocument.Parse(json, Options);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("HOST_INFO is not a JSON object.");
        string? name = GetString(root, "NAME");
        string? ip = GetString(root, "OSC_IP");
        int? port = GetInt(root, "OSC_PORT");
        string transport = GetString(root, "OSC_TRANSPORT") ?? "UDP"; // absent means UDP (spec)
        var ext = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (root.TryGetProperty("EXTENSIONS", out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) ext[p.Name] = p.Value.GetBoolean();
        if (port is < 1 or > 65535) port = null;
        return new OscQueryHostInfo(name, ip, port, transport, ext);
    }

    public static OscQueryNode ParseNode(string json)
    {
        using var doc = JsonDocument.Parse(json, Options);
        return ParseNode(doc.RootElement, 0);
    }

    static OscQueryNode ParseNode(JsonElement e, int depth)
    {
        if (e.ValueKind != JsonValueKind.Object || depth > 64) throw new FormatException("OSCQuery node is not a JSON object.");
        string path = GetString(e, "FULL_PATH") ?? throw new FormatException("OSCQuery node has no FULL_PATH.");
        var contents = new Dictionary<string, OscQueryNode>(StringComparer.Ordinal);
        if (e.TryGetProperty("CONTENTS", out var c) && c.ValueKind == JsonValueKind.Object)
            foreach (var p in c.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object) contents[p.Name] = ParseNode(p.Value, depth + 1);
        JsonElement? value = e.TryGetProperty("VALUE", out var v) ? v.Clone() : null;
        return new OscQueryNode(path, GetString(e, "TYPE"), GetInt(e, "ACCESS"), GetString(e, "DESCRIPTION"), contents, value);
    }

    /// <summary>Avatar parameters below a /avatar or /avatar/parameters node. Names may contain '/'
    /// (they then appear as nested containers). Types: f = Float, i = Int, T/F = Bool; other
    /// types are not avatar parameter types and are skipped.</summary>
    public static Dictionary<string, AvatarParameterType> ExtractAvatarParameters(OscQueryNode node)
    {
        const string prefix = "/avatar/parameters/";
        var result = new Dictionary<string, AvatarParameterType>(StringComparer.Ordinal);
        var start = node;
        if (node.FullPath is "/" && node.Contents.TryGetValue("avatar", out var av)) start = av;
        if (start.FullPath is "/avatar" && start.Contents.TryGetValue("parameters", out var ps)) start = ps;
        if (start.FullPath.TrimEnd('/') != "/avatar/parameters") return result;
        var stack = new Stack<OscQueryNode>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            foreach (var child in n.Contents.Values) stack.Push(child);
            if (n.Type is null || !n.FullPath.StartsWith(prefix, StringComparison.Ordinal)) continue;
            AvatarParameterType? t = n.Type switch
            {
                "f" => AvatarParameterType.Float,
                "i" => AvatarParameterType.Int,
                "T" or "F" => AvatarParameterType.Bool,
                _ => null,
            };
            if (t is { } type) result[n.FullPath[prefix.Length..]] = type;
        }
        return result;
    }

    static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static int? GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : null;
}
