using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutoComputerUse;

public sealed class RpcError(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>MCP over stdio: newline-delimited JSON-RPC 2.0. stdout carries protocol only; logs go to stderr.</summary>
public sealed class McpServer
{
    public const string Name = "auto-computer-use";
    public static readonly string Version = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    static readonly string[] Supported = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    readonly Stream _out = Console.OpenStandardOutput();
    readonly object _lock = new();

    public void Run()
    {
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? msg;
            try { msg = JsonNode.Parse(line); }
            catch { Send(Error(null, -32700, "Parse error")); continue; }

            if (msg is JsonArray batch)
            {
                var replies = new JsonArray();
                foreach (var m in batch)
                    if (m is JsonObject o && Handle(o) is { } r) replies.Add((JsonNode)r);
                if (replies.Count > 0) Send(replies);
            }
            else if (msg is JsonObject obj && Handle(obj) is { } reply)
            {
                Send(reply);
            }
        }
    }

    JsonObject? Handle(JsonObject m)
    {
        var id = m["id"]?.DeepClone();
        string? method = m["method"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (method is null) return null; // a response to something we never send
        bool notification = id is null;
        try
        {
            var p = m["params"] as JsonObject ?? new JsonObject();
            JsonNode? result = method switch
            {
                "initialize" => Initialize(p),
                "ping" => new JsonObject(),
                "tools/list" => Tools.List(),
                "tools/call" => Tools.Call(p),
                _ when method.StartsWith("notifications/", StringComparison.Ordinal) => null,
                _ => throw new RpcError(-32601, $"Method not found: {method}"),
            };
            if (notification) return null;
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new JsonObject() };
        }
        catch (RpcError e) { return notification ? null : Error(id, e.Code, e.Message); }
        catch (Exception e) { return notification ? null : Error(id, -32603, e.Message); }
    }

    static JsonObject Initialize(JsonObject p)
    {
        string requested = p["protocolVersion"]?.GetValue<string>() ?? Supported[1];
        string version = Supported.Contains(requested) ? requested : Supported[1];
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = Name,
                ["title"] = "Auto Computer Use (Windows)",
                ["version"] = Version,
            },
            ["instructions"] = Instructions,
        };
    }

    public const string Instructions = """
        Auto Computer Use lets you see and operate this Windows PC with the user's mouse and keyboard.

        Loop: look -> act -> verify.
        1. Look: `screenshot` (pixels) and/or `ui_tree` / `ui_find` (the real controls as text, with ids).
        2. Act: prefer `ui_act` on an element id (exact, DPI-proof, works in background mode).
           Otherwise use `click`, `drag`, `scroll`, `type_text`, `press_keys`.
           Coordinates are pixels of the MOST RECENT screenshot image, unless coordinate_space is "screen".
        3. Verify: pass `"screenshot": true` on an action to get a fresh screenshot back in the same call.

        Modes (`set_mode`): drive = real input; background = UI Automation + window messages, never moves the
        user's pointer; dry_run = shows what would happen, changes nothing.

        Safety: the user can press Esc twice to stop you. After that, actions fail with STOPPED: do not retry,
        tell the user and ask. Irreversible-looking actions (send, delete, buy, pay, ...) open a confirmation
        dialog that only the human can answer; if declined, do not retry. While the user is moving the mouse
        or typing, actions pause. Never type passwords or payment details for the user.
        """;

    static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    void Send(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(w);
        ms.WriteByte((byte)'\n');
        lock (_lock)
        {
            _out.Write(ms.GetBuffer(), 0, (int)ms.Length);
            _out.Flush();
        }
    }
}
