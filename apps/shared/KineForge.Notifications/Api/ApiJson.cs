// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Api;

/// <summary>Error codes the local API returns. Stable: clients may switch on them.</summary>
public static class ApiErrorCodes
{
    public const string MalformedRequest = "malformed_request";
    public const string UnsupportedVersion = "unsupported_version";
    public const string MessageTooLarge = "message_too_large";
    public const string InvalidNumber = "invalid_number";
    public const string Unauthenticated = "unauthenticated";
    public const string AuthFailed = "auth_failed";
    public const string PairingDenied = "pairing_denied";
    public const string PairingTimeout = "pairing_timeout";
    public const string PairingUnavailable = "pairing_unavailable";
    public const string Forbidden = "forbidden";
    public const string UnknownMethod = "unknown_method";
    public const string UnknownEventFamily = "unknown_event_family";
    public const string InvalidParams = "invalid_params";
    public const string RateLimited = "rate_limited";
    public const string NotFound = "not_found";
    public const string Unavailable = "unavailable";
    public const string Internal = "internal_error";
}

/// <summary>JSON envelope handling shared by the server and tests.</summary>
public static partial class ApiJson
{
    public const int Version = 1;
    public const int MaxRequestIdLength = 128;
    public const int MaxDepth = 32;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        MaxDepth = MaxDepth,
    };

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };
    private static readonly JsonDocumentOptions DocOptions = new() { MaxDepth = MaxDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    [GeneratedRegex("^[a-z][a-zA-Z0-9]*(\\.[a-z][a-zA-Z0-9]*)+$")]
    internal static partial Regex MethodName();

    [GeneratedRegex("^[a-z][a-z0-9]*(\\.[a-z][a-z0-9]*)+$")]
    internal static partial Regex ScopeName();

    public static bool IsValidScope(string? s) => s != null && s.Length <= 64 && ScopeName().IsMatch(s);
    public static bool IsValidMethod(string? s) => s != null && s.Length <= 64 && MethodName().IsMatch(s);

    /// <summary>Parses an envelope. On failure returns the error and, when it could be read, the requestId.</summary>
    public static bool TryParseRequest(ReadOnlySpan<byte> utf8, out ApiRequest? request, out ApiError? error, out string requestId)
    {
        request = null;
        error = null;
        requestId = "";
        JsonNode? root;
        try { root = JsonNode.Parse(utf8, NodeOptions, DocOptions); }
        catch (JsonException) { error = new(ApiErrorCodes.MalformedRequest, "message is not valid JSON"); return false; }
        catch (ArgumentException) { error = new(ApiErrorCodes.MalformedRequest, "message is not valid UTF-8 JSON"); return false; }

        if (root is not JsonObject obj) { error = new(ApiErrorCodes.MalformedRequest, "message must be a JSON object"); return false; }
        if (obj["requestId"] is JsonValue rid && rid.TryGetValue<string>(out var ridStr) && ridStr.Length is > 0 and <= MaxRequestIdLength
            && !NotificationHub.HasControlChars(ridStr, false))
            requestId = ridStr;
        else { error = new(ApiErrorCodes.MalformedRequest, $"requestId must be a string of 1..{MaxRequestIdLength} characters"); return false; }

        if (!ContainsOnlyFiniteNumbers(obj)) { error = new(ApiErrorCodes.InvalidNumber, "numbers must be finite"); return false; }

        if (obj["version"] is not JsonValue v || !v.TryGetValue<int>(out var version))
        { error = new(ApiErrorCodes.MalformedRequest, "version must be an integer"); return false; }
        if (version != Version) { error = new(ApiErrorCodes.UnsupportedVersion, $"only version {Version} is supported"); return false; }

        if (obj["method"] is not JsonValue m || !m.TryGetValue<string>(out var method) || !IsValidMethod(method))
        { error = new(ApiErrorCodes.MalformedRequest, "method must look like \"group.name\""); return false; }

        JsonObject? p = null;
        if (obj["params"] is { } pn)
        {
            if (pn is not JsonObject po) { error = new(ApiErrorCodes.MalformedRequest, "params must be an object"); return false; }
            p = po;
        }
        foreach (var kv in obj)
            if (kv.Key is not ("version" or "requestId" or "method" or "params"))
            { error = new(ApiErrorCodes.MalformedRequest, $"unknown envelope field '{kv.Key}'"); return false; }

        obj.Remove("params");   // detach so the handler gets a root object
        request = new ApiRequest(version, requestId, method, p);
        return true;
    }

    /// <summary>True when every number in the tree parses as a finite double.</summary>
    public static bool ContainsOnlyFiniteNumbers(JsonNode? node)
    {
        switch (node)
        {
            case null: return true;
            case JsonObject o:
                foreach (var kv in o) if (!ContainsOnlyFiniteNumbers(kv.Value)) return false;
                return true;
            case JsonArray a:
                foreach (var x in a) if (!ContainsOnlyFiniteNumbers(x)) return false;
                return true;
            case JsonValue v:
                if (v.GetValueKind() != JsonValueKind.Number) return true;
                // Parsed values are JsonElements; values built in code wrap a CLR number.
                if (v.TryGetValue<JsonElement>(out var el)) return el.TryGetDouble(out var ed) && double.IsFinite(ed);
                if (v.TryGetValue<double>(out var d)) return double.IsFinite(d);
                if (v.TryGetValue<float>(out var f)) return float.IsFinite(f);
                return true;   // integer and decimal types are always finite
            default: return true;
        }
    }

    public static ApiResponse Ok(string requestId, JsonNode? result = null) => new(Version, requestId, true, result);
    public static ApiResponse Fail(string requestId, string code, string message, bool retryable = false) =>
        new(Version, requestId, false, null, new ApiError(code, message, retryable));

    public static byte[] Serialize(ApiResponse r) => JsonSerializer.SerializeToUtf8Bytes(r, Options);
    public static byte[] Serialize(ApiEvent e) => JsonSerializer.SerializeToUtf8Bytes(e, Options);

    // ---- param helpers for handlers --------------------------------------------------------

    public static bool TryGetString(JsonObject? p, string name, bool required, int maxLength, out string? value, out string? error)
    {
        value = null;
        error = null;
        var node = p?[name];
        if (node is null)
        {
            if (required) error = $"'{name}' is required";
            return !required;
        }
        if (node is not JsonValue v || !v.TryGetValue<string>(out var s)) { error = $"'{name}' must be a string"; return false; }
        if (s.Length > maxLength) { error = $"'{name}' is longer than {maxLength} characters"; return false; }
        value = s;
        return true;
    }
}
