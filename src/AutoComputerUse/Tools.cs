using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace AutoComputerUse;

public static class Tools
{
    // ===================================================================== schema

    const string CoordProps = """
        "coordinate_space": { "type": "string", "enum": ["image", "screen"], "default": "image",
          "description": "image = pixels of the most recent screenshot (default); screen = physical screen pixels" },
        "screenshot": { "type": "boolean", "default": false, "description": "Return a fresh screenshot after the action" }
        """;

    static readonly (string name, string title, string desc, string schema, bool readOnly, bool destructive)[] Defs =
    [
        ("screenshot", "Screenshot",
         "Capture the screen (or one monitor / one window) as an image. Sets the coordinate space for later clicks. " +
         "Default: the monitor that holds the foreground window. Windows are captured even when covered.",
         """
         { "type": "object", "properties": {
             "window":  { "type": "string", "description": "Capture only this window: title substring, process name, handle (0x...) or 'foreground'" },
             "monitor": { "type": "integer", "description": "Monitor index from screen_info (0 = primary)" },
             "all_monitors": { "type": "boolean", "description": "Capture the whole virtual desktop" },
             "max_size": { "type": "integer", "default": 1568, "description": "Longest image edge in pixels (256-2560)" }
         } }
         """, true, false),

        ("screen_info", "Screen info",
         "Monitors (bounds, DPI scale), cursor position, foreground window, current mode and safety state.",
         """{ "type": "object", "properties": {} }""", true, false),

        ("list_windows", "List windows",
         "Visible top-level windows with handle, title, process and position.",
         """{ "type": "object", "properties": {} }""", true, false),

        ("focus_window", "Focus window",
         "Bring a window to the front (restores it if minimized).",
         """
         { "type": "object", "required": ["window"], "properties": {
             "window": { "type": "string", "description": "Title substring, process name or handle (0x...)" }
         } }
         """, false, false),

        ("ui_tree", "UI tree",
         "Read a window's controls via Windows UI Automation as compact indented text: " +
         "[id] Type \"Name\" #automationId @x,y (center, in screenshot image coordinates when visible). " +
         "Ids are valid until the next ui_tree/ui_find call. Much cheaper than screenshots for finding buttons and fields.",
         """
         { "type": "object", "properties": {
             "window":    { "type": "string", "default": "foreground", "description": "Window spec, or 'desktop' for top-level windows only" },
             "max_depth": { "type": "integer", "default": 25 },
             "max_nodes": { "type": "integer", "default": 300 },
             "all":       { "type": "boolean", "default": false, "description": "Include unnamed layout containers too" }
         } }
         """, true, false),

        ("ui_find", "Find controls",
         "Search a window's UI Automation controls by visible name / automation id (substring, case-insensitive) and/or control type.",
         """
         { "type": "object", "properties": {
             "query":        { "type": "string", "description": "Text to look for in the name or automation id" },
             "control_type": { "type": "string", "description": "e.g. Button, Edit, CheckBox, ListItem, MenuItem, Hyperlink, TabItem" },
             "window":       { "type": "string", "default": "foreground" },
             "max_results":  { "type": "integer", "default": 20 }
         } }
         """, true, false),

        ("ui_act", "Act on control",
         "Operate a control by id from ui_tree/ui_find. In drive mode invoke/toggle/select/set_value move the user's real pointer " +
         "to the control and click (set_value then types), so the user sees it; in background mode they run through UI Automation " +
         "without touching the pointer. click / double_click / right_click click the control's live center.",
         $$"""
         { "type": "object", "required": ["id", "action"], "properties": {
             "id":     { "type": "integer" },
             "action": { "type": "string", "enum": ["invoke", "click", "double_click", "right_click", "set_value", "get_value",
                          "toggle", "select", "expand", "collapse", "focus", "scroll_into_view"] },
             "value":  { "type": "string", "description": "Text for set_value" },
             "screenshot": { "type": "boolean", "default": false }
         } }
         """, false, true),

        ("click", "Click",
         "Click at a point. In drive mode the pointer glides there smoothly first.",
         $$"""
         { "type": "object", "required": ["x", "y"], "properties": {
             "x": { "type": "number" }, "y": { "type": "number" },
             "button": { "type": "string", "enum": ["left", "right", "middle"], "default": "left" },
             "clicks": { "type": "integer", "minimum": 1, "maximum": 3, "default": 1 },
             "modifiers": { "type": "string", "description": "Keys held during the click, e.g. 'ctrl' or 'ctrl+shift'" },
             {{CoordProps}}
         } }
         """, false, true),

        ("move_mouse", "Move mouse",
         "Glide the pointer to a point (hover). Drive mode only.",
         $$"""
         { "type": "object", "required": ["x", "y"], "properties": {
             "x": { "type": "number" }, "y": { "type": "number" },
             {{CoordProps}}
         } }
         """, false, false),

        ("drag", "Drag",
         "Press at one point, glide to another, release.",
         $$"""
         { "type": "object", "required": ["from_x", "from_y", "to_x", "to_y"], "properties": {
             "from_x": { "type": "number" }, "from_y": { "type": "number" },
             "to_x": { "type": "number" }, "to_y": { "type": "number" },
             "button": { "type": "string", "enum": ["left", "right", "middle"], "default": "left" },
             {{CoordProps}}
         } }
         """, false, true),

        ("scroll", "Scroll",
         "Scroll the mouse wheel at a point (default: center of the last screenshot).",
         $$"""
         { "type": "object", "properties": {
             "x": { "type": "number" }, "y": { "type": "number" },
             "direction": { "type": "string", "enum": ["up", "down", "left", "right"], "default": "down" },
             "amount": { "type": "integer", "minimum": 1, "maximum": 30, "default": 3, "description": "Wheel notches" },
             {{CoordProps}}
         } }
         """, false, false),

        ("type_text", "Type text",
         "Type text into the focused control (any language, IME-safe). '\\n' presses Enter, '\\t' presses Tab.",
         """
         { "type": "object", "required": ["text"], "properties": {
             "text": { "type": "string" },
             "window": { "type": "string", "description": "Background mode only: target window" },
             "screenshot": { "type": "boolean", "default": false }
         } }
         """, false, true),

        ("press_keys", "Press keys",
         "Press a key or shortcut: enter, esc, tab, ctrl+c, ctrl+shift+t, alt+tab, win+r, f5, pagedown, ...",
         """
         { "type": "object", "required": ["keys"], "properties": {
             "keys": { "type": "string" },
             "repeat": { "type": "integer", "minimum": 1, "maximum": 50, "default": 1 },
             "window": { "type": "string", "description": "Background mode only: target window" },
             "screenshot": { "type": "boolean", "default": false }
         } }
         """, false, true),

        ("wait", "Wait",
         "Wait for the UI to settle (max 15000 ms).",
         """
         { "type": "object", "properties": {
             "ms": { "type": "integer", "default": 1000 },
             "screenshot": { "type": "boolean", "default": false }
         } }
         """, true, false),

        ("set_mode", "Set mode",
         "drive = real mouse/keyboard; background = UI Automation + window messages, never moves the user's pointer; " +
         "dry_run = show what would happen without doing it. Switching to drive may ask the user.",
         """
         { "type": "object", "required": ["mode"], "properties": {
             "mode": { "type": "string", "enum": ["drive", "background", "dry_run"] }
         } }
         """, false, false),
    ];

    public static JsonObject List()
    {
        var arr = new JsonArray();
        foreach (var d in Defs)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["name"] = d.name,
                ["title"] = d.title,
                ["description"] = d.desc,
                ["inputSchema"] = JsonNode.Parse(d.schema),
                ["annotations"] = new JsonObject
                {
                    ["title"] = d.title,
                    ["readOnlyHint"] = d.readOnly,
                    ["destructiveHint"] = d.destructive,
                    ["openWorldHint"] = false,
                },
            });
        }
        return new JsonObject { ["tools"] = arr };
    }

    // ===================================================================== dispatch

    sealed class Result
    {
        public readonly List<JsonNode> Content = [];
        public string? Summary;
        public Result Text(string s) { Content.Add(new JsonObject { ["type"] = "text", ["text"] = s }); Summary ??= Short(s); return this; }
        public Result Image(byte[] png) { Content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(png), ["mimeType"] = "image/png" }); return this; }
        static string Short(string s) => s.Length <= 160 ? s : s[..160];
    }

    static double _gateMs;

    public static JsonObject Call(JsonObject p)
    {
        string name = p["name"]?.GetValue<string>() ?? throw new RpcError(-32602, "Missing tool name");
        var a = p["arguments"] as JsonObject ?? new JsonObject();
        if (!Defs.Any(d => d.name == name)) throw new RpcError(-32602, $"Unknown tool: {name}");

        var sw = Stopwatch.StartNew();
        _gateMs = 0;
        try
        {
            var r = name switch
            {
                "screenshot" => Screenshot(a),
                "screen_info" => ScreenInfo(),
                "list_windows" => ListWindows(),
                "focus_window" => FocusWindow(a),
                "ui_tree" => UiTree(a),
                "ui_find" => UiFind(a),
                "ui_act" => UiAct(a),
                "click" => Click(a),
                "move_mouse" => MoveMouse(a),
                "drag" => Drag(a),
                "scroll" => Scroll(a),
                "type_text" => TypeText(a),
                "press_keys" => PressKeys(a),
                "wait" => Wait(a),
                "set_mode" => SetMode(a),
                _ => throw new ToolError("unreachable"),
            };
            if (Bool(a, "screenshot") && name != "screenshot")
            {
                Thread.Sleep(350);
                var shot = Screenshot(_lastShotArgs ?? new JsonObject());
                r.Content.AddRange(shot.Content);
            }
            RunLog.Write(name, Safety.ModeName(Safety.Mode), true, sw.Elapsed.TotalMilliseconds, _gateMs, r.Summary, null);
            return new JsonObject { ["content"] = new JsonArray([.. r.Content]), ["isError"] = false };
        }
        catch (Exception e) when (e is ToolError or ArgumentException or FormatException or InvalidOperationException)
        {
            RunLog.Write(name, Safety.ModeName(Safety.Mode), false, sw.Elapsed.TotalMilliseconds, _gateMs, null, e.Message);
            return Fail(e.Message);
        }
        catch (Exception e)
        {
            Log.Error($"{name}: {e}");
            RunLog.Write(name, Safety.ModeName(Safety.Mode), false, sw.Elapsed.TotalMilliseconds, _gateMs, null, e.Message);
            return Fail($"{e.GetType().Name}: {e.Message}");
        }
    }

    static JsonObject Fail(string msg) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = msg }),
        ["isError"] = true,
    };

    // ===================================================================== args

    static string? Str(JsonObject a, string k) => a[k] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonNode n => n.ToJsonString(),
    };

    static double? Num(JsonObject a, string k) => a[k] switch
    {
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var d2) => d2,
        _ => null,
    };

    static int Int(JsonObject a, string k, int def) => Num(a, k) is { } d ? (int)Math.Round(d) : def;

    static bool Bool(JsonObject a, string k) => a[k] switch
    {
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Equals("true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    static double Req(JsonObject a, string k) => Num(a, k) ?? throw new ToolError($"Missing number `{k}`.");

    static MouseButton Button(JsonObject a) => (Str(a, "button") ?? "left").ToLowerInvariant() switch
    {
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => MouseButton.Left,
    };

    // ===================================================================== coordinates

    static CoordSpace? _space;
    static JsonObject? _lastShotArgs;

    static POINT ToScreen(JsonObject a, double x, double y)
    {
        bool screen = (Str(a, "coordinate_space") ?? "image").Equals("screen", StringComparison.OrdinalIgnoreCase);
        POINT p;
        if (screen || _space is null)
        {
            p = new POINT((int)Math.Round(x), (int)Math.Round(y));
        }
        else
        {
            if (!_space.InImage(x, y))
                throw new ToolError($"({x},{y}) is outside the last screenshot ({_space.ImageW}x{_space.ImageH}).");
            p = _space.ToScreen(x, y);
        }
        var vs = Screen.VirtualScreen();
        if (!vs.Contains(p.X, p.Y)) throw new ToolError($"Screen point ({p.X},{p.Y}) is off-screen {vs}.");
        return p;
    }

    static string Where(POINT p)
    {
        if (_space is null) return $"screen ({p.X},{p.Y})";
        var (x, y) = _space.FromScreen(p.X, p.Y);
        return $"({x},{y})";
    }

    // ===================================================================== look

    static Result Screenshot(JsonObject a)
    {
        _lastShotArgs = (JsonObject)a.DeepClone();
        _lastShotArgs.Remove("screenshot");
        int maxEdge = Math.Clamp(Int(a, "max_size", 1568), 256, 2560);
        Bitmap32 bmp;
        RECT src;
        string label;
        var win = Str(a, "window");
        if (!string.IsNullOrWhiteSpace(win))
        {
            var hwnd = Screen.ResolveWindow(win);
            (bmp, src) = Screen.CaptureWindow(hwnd);
            label = "window " + Screen.Describe(hwnd);
        }
        else if (Bool(a, "all_monitors"))
        {
            src = Screen.VirtualScreen();
            bmp = Screen.CaptureRect(src);
            label = "all monitors";
        }
        else
        {
            var mons = Screen.Monitors();
            Monitor m;
            if (Num(a, "monitor") is { } mi)
            {
                int i = (int)mi;
                if (i < 0 || i >= mons.Count) throw new ToolError($"Monitor {i} does not exist (0..{mons.Count - 1}).");
                m = mons[i];
            }
            else
            {
                var fg = User32.GetForegroundWindow();
                var r = fg != 0 ? Screen.FrameRect(fg) : default;
                int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
                m = fg != 0 ? mons.FirstOrDefault(x => x.Bounds.Contains(cx, cy)) ?? mons[0] : mons[0];
            }
            src = m.Bounds;
            bmp = Screen.CaptureRect(src);
            label = $"monitor {m.Index}{(m.Primary ? " (primary)" : "")}";
        }

        int pixelBudget = (int)(1.15e6 * Math.Pow(maxEdge / 1568.0, 2));
        var (w, h) = Screen.FitSize(bmp.W, bmp.H, maxEdge, Math.Max(200_000, pixelBudget));
        var img = Screen.Resize(bmp, w, h);
        _space = new CoordSpace(src.Left, src.Top, bmp.W, bmp.H, w, h, label);

        User32.GetCursorPos(out var cur);
        string cursor = "outside this image";
        if (src.Contains(cur.X, cur.Y))
        {
            var (ix, iy) = _space.FromScreen(cur.X, cur.Y);
            Screen.DrawCursorMarker(img, (int)ix, (int)iy, 1f);
            cursor = $"({ix},{iy}) (white ring)";
        }

        var png = Png.Encode(img);
        var fgw = User32.GetForegroundWindow();
        var text = $"Screenshot of {label}: {bmp.W}x{bmp.H} screen px -> image {w}x{h} (scale {_space.Scale:0.####}). " +
                   $"Use this image's pixel coordinates for click/drag/scroll. Cursor: {cursor}. " +
                   $"Foreground: {(fgw != 0 ? Screen.Describe(fgw) : "none")}. Mode: {Safety.ModeName(Safety.Mode)}.";
        var res = new Result();
        res.Image(png).Text(text);
        res.Summary = $"{label} {w}x{h}";
        return res;
    }

    static Result ScreenInfo()
    {
        var sb = new StringBuilder();
        var vs = Screen.VirtualScreen();
        sb.AppendLine($"Virtual desktop: {vs}");
        foreach (var m in Screen.Monitors())
            sb.AppendLine($"Monitor {m.Index}{(m.Primary ? " (primary)" : "")}: {m.Bounds}, work area {m.Work}, scale {m.Dpi * 100 / 96}% ({m.Device})");
        User32.GetCursorPos(out var c);
        sb.AppendLine($"Cursor: screen ({c.X},{c.Y})");
        var fg = User32.GetForegroundWindow();
        sb.AppendLine($"Foreground window: {(fg != 0 ? Screen.Describe(fg) : "none")}");
        sb.AppendLine($"Mode: {Safety.ModeName(Safety.Mode)}; confirm risky actions: {(Safety.ConfirmRisky ? "on" : "off")}; " +
                      $"emergency stop: {(Safety.Stopped ? "STOPPED" : "armed (Esc x2)")}");
        sb.AppendLine(_space is null
            ? "Coordinate space: screen pixels (no screenshot yet)"
            : $"Coordinate space: last screenshot of {_space.Label}, image {_space.ImageW}x{_space.ImageH}, scale {_space.Scale:0.####}");
        sb.Append($"Server: {McpServer.Name} {McpServer.Version}");
        return new Result().Text(sb.ToString());
    }

    static Result ListWindows()
    {
        var sb = new StringBuilder();
        foreach (var w in Screen.Windows())
        {
            sb.Append($"0x{w.Handle:X}  \"{w.Title}\"  {w.Process}  {w.Rect}");
            if (w.Foreground) sb.Append("  [foreground]");
            if (w.Minimized) sb.Append("  [minimized]");
            else if (w.Maximized) sb.Append("  [maximized]");
            sb.AppendLine();
        }
        return new Result().Text(sb.Length == 0 ? "No visible windows." : sb.ToString().TrimEnd());
    }

    static Result UiTree(JsonObject a)
    {
        var spec = Str(a, "window");
        bool desktop = string.Equals(spec, "desktop", StringComparison.OrdinalIgnoreCase);
        nint hwnd = desktop ? 0 : Screen.ResolveWindow(spec);
        var snap = Uia.Tree(hwnd, desktop ? 1 : Math.Clamp(Int(a, "max_depth", 25), 1, 60),
            Math.Clamp(Int(a, "max_nodes", 300), 10, 2000), null, Bool(a, "all"));
        var sb = new StringBuilder();
        sb.AppendLine($"UI tree of {(desktop ? "the desktop" : Screen.Describe(hwnd))} — {snap.Nodes.Count} controls" +
                      (snap.Truncated ? " (truncated; raise max_nodes or use ui_find)" : "") +
                      (_space is null ? ", @ = screen px" : ", @ = image px of last screenshot"));
        foreach (var n in snap.Nodes) sb.AppendLine(Uia.Format(n, _space));
        return new Result().Text(sb.ToString().TrimEnd());
    }

    static Result UiFind(JsonObject a)
    {
        var q = Str(a, "query");
        var ct = Str(a, "control_type");
        if (string.IsNullOrWhiteSpace(q) && string.IsNullOrWhiteSpace(ct)) throw new ToolError("Give `query` and/or `control_type`.");
        nint hwnd = Screen.ResolveWindow(Str(a, "window"));
        int max = Math.Clamp(Int(a, "max_results", 20), 1, 200);
        bool Match(Uia.Node n) =>
            (string.IsNullOrWhiteSpace(q) || n.Name.Contains(q!, StringComparison.OrdinalIgnoreCase) ||
             n.AutomationId.Contains(q!, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(ct) || n.Type.Equals(ct, StringComparison.OrdinalIgnoreCase));
        var snap = Uia.Tree(hwnd, 60, max + 1, Match, all: true);
        var hits = snap.Nodes.Where(Match).ToList();
        if (hits.Count == 0) return new Result().Text($"No controls match in {Screen.Describe(hwnd)}. Try ui_tree, or a screenshot.");
        var sb = new StringBuilder($"{hits.Count} match(es) in {Screen.Describe(hwnd)}:\n");
        foreach (var n in hits) sb.AppendLine(Uia.Format(n, _space, indent: false));
        return new Result().Text(sb.ToString().TrimEnd());
    }

    // ===================================================================== act

    static void Gate(string what, string? risk, POINT? at)
    {
        var sw = Stopwatch.StartNew();
        try { Safety.Gate(what, Safety.Mode == Mode.DryRun ? null : risk, at); }
        finally { _gateMs += sw.Elapsed.TotalMilliseconds; }
    }

    static Result DryRun(string what, POINT? at)
    {
        if (at is { } p) Overlay.Ripple(p.X, p.Y, Accent.DryRun);
        Overlay.Status("預覽：" + what, Accent.DryRun, at);
        return new Result().Text($"[dry_run] Would {what}. Nothing was executed (set_mode drive to act).");
    }

    static Result FocusWindow(JsonObject a)
    {
        var hwnd = Screen.ResolveWindow(Str(a, "window") ?? throw new ToolError("Missing `window`."));
        var desc = Screen.Describe(hwnd);
        Gate($"切換到視窗 {desc}", null, null);
        if (Safety.Mode == Mode.DryRun) return DryRun($"focus {desc}", null);
        if (User32.IsIconic(hwnd) != 0) User32.ShowWindow(hwnd, W.SW_RESTORE);

        var fg = User32.GetForegroundWindow();
        uint me = Kernel32.GetCurrentThreadId();
        uint fgThread = fg != 0 ? User32.GetWindowThreadProcessId(fg, out _) : 0;
        if (fgThread != 0 && fgThread != me) User32.AttachThreadInput(me, fgThread, 1);
        User32.BringWindowToTop(hwnd);
        User32.SetForegroundWindow(hwnd);
        if (fgThread != 0 && fgThread != me) User32.AttachThreadInput(me, fgThread, 0);

        if (User32.GetForegroundWindow() != hwnd)
        {
            // Windows only lets the last input source change focus: tap Alt, then retry.
            Input.Key(0x12, false);
            Input.Key(0x12, true);
            User32.SetForegroundWindow(hwnd);
        }
        Thread.Sleep(120);
        bool ok = User32.GetForegroundWindow() == hwnd;
        var r = Screen.FrameRect(hwnd);
        Overlay.Status("切換到 " + Screen.Title(hwnd), Safety.ModeAccent, new POINT(r.Left + r.Width / 2, r.Top + 1));
        return new Result().Text(ok ? $"Focused {desc}." : $"Asked Windows to focus {desc}, but another window kept focus. Try clicking its title bar.");
    }

    static Result UiAct(JsonObject a)
    {
        int id = Int(a, "id", -1);
        string action = (Str(a, "action") ?? throw new ToolError("Missing `action`.")).ToLowerInvariant();
        var node = Uia.Get(id);
        string label = $"[{id}] {node.Type} \"{node.Name}\"";

        if (action == "get_value")
            return new Result().Text($"{label} value: {Uia.Do(id, "get_value", null)}");

        var rect = Uia.LiveRect(id);
        var center = new POINT(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        bool hasPoint = !rect.IsEmpty;
        string? risk = action switch
        {
            "set_value" when node.Password => "要在密碼欄位填入內容",
            "focus" or "expand" or "collapse" or "scroll_into_view" or "set_value" => null,
            _ => Safety.RiskOf(node.Name + " | " + node.AutomationId),
        };
        string what = action switch
        {
            "set_value" => $"在 {node.Type}「{node.Name}」填入文字",
            _ => $"{action} {node.Type}「{node.Name}」",
        };
        Gate(what, risk, hasPoint ? center : null);
        if (Safety.Mode == Mode.DryRun) return DryRun($"{action} {label}", hasPoint ? center : null);

        Overlay.Status(Short(what), Safety.ModeAccent, hasPoint ? center : null);
        string done;
        if (action is "click" or "double_click" or "right_click")
        {
            if (!hasPoint) throw new ToolError($"{label} has no on-screen position. Try action \"invoke\" or scroll_into_view.");
            int clicks = action == "double_click" ? 2 : 1;
            var btn = action == "right_click" ? MouseButton.Right : MouseButton.Left;
            if (Safety.Mode == Mode.Background)
            {
                string? how = action == "click" ? Uia.Invoke(id) : null;
                Overlay.Ripple(center.X, center.Y, Safety.ModeAccent);
                if (how is null) BackgroundInput.Click(center.X, center.Y, btn, clicks);
                done = $"{action} {label} ({how ?? "window message"}, pointer untouched)";
            }
            else
            {
                Input.Click(center.X, center.Y, btn, clicks, []);
                done = $"{action} {label} at {Where(center)}";
            }
        }
        else if (Safety.Mode == Mode.Drive && hasPoint && action is "invoke" or "press" or "toggle" or "select" or "set_value"
                 && Reachable(center, node))
        {
            // Drive mode uses the user's real pointer, visibly, instead of triggering the control behind the scenes.
            Input.Click(center.X, center.Y, MouseButton.Left, 1, []);
            if (action == "set_value")
            {
                Thread.Sleep(90);
                Input.Combo(Keys.Parse("ctrl+a"));
                Thread.Sleep(30);
                Input.Type(Str(a, "value") ?? throw new ToolError("set_value needs `value`."));
                done = $"{label}: clicked with the mouse and typed the value";
            }
            else done = $"{label}: clicked with the mouse at {Where(center)}";
        }
        else
        {
            if (hasPoint) Overlay.Ripple(center.X, center.Y, Safety.ModeAccent);
            var how = Uia.Do(id, action, Str(a, "value"));
            done = $"{label}: {how}" + (Safety.Mode == Mode.Drive && hasPoint && action is "invoke" or "toggle" or "select" or "set_value"
                ? " (control was covered, used UI Automation instead of the mouse)" : "");
        }
        return new Result().Text(done + ".");
    }

    static Result Click(JsonObject a)
    {
        var p = ToScreen(a, Req(a, "x"), Req(a, "y"));
        var btn = Button(a);
        int clicks = Math.Clamp(Int(a, "clicks", 1), 1, 3);
        var mods = new List<ushort>();
        if (Str(a, "modifiers") is { Length: > 0 } ms)
        {
            var chord = Keys.Parse(ms + "+a"); // reuse the parser for "ctrl+shift"
            mods.AddRange(chord.Modifiers.Where(m => m != 0x10 || ms.Contains("shift", StringComparison.OrdinalIgnoreCase)));
        }
        var hit = Uia.At(p.X, p.Y);
        string target = hit is null ? "" : FirstName(hit.Text);
        string what = (clicks == 2 ? "雙擊" : btn == MouseButton.Right ? "右鍵點擊" : "點擊") +
                      (target.Length > 0 ? $"「{target}」" : $" {Where(p)}");
        Gate(what, btn == MouseButton.Left ? Safety.RiskOf(hit?.Text) : null, p);
        if (Safety.Mode == Mode.DryRun) return DryRun($"{btn.ToString().ToLowerInvariant()}-click x{clicks} at {Where(p)}" + (target.Length > 0 ? $" on \"{target}\"" : ""), p);

        Overlay.Status(Short(what), Safety.ModeAccent, p);
        if (Safety.Mode == Mode.Background)
        {
            Overlay.Ripple(p.X, p.Y, Safety.ModeAccent);
            if (mods.Count > 0) throw new ToolError("Modifier clicks need drive mode.");
            var h = BackgroundInput.Click(p.X, p.Y, btn, clicks);
            return new Result().Text($"Sent {btn} click x{clicks} to {Screen.Describe(User32.GetAncestor(h, W.GA_ROOT))} at {Where(p)} (pointer untouched).");
        }
        Input.Click(p.X, p.Y, btn, clicks, mods);
        return new Result().Text($"Clicked {btn.ToString().ToLowerInvariant()} x{clicks} at {Where(p)}" + (target.Length > 0 ? $" on \"{target}\"." : "."));
    }

    static Result MoveMouse(JsonObject a)
    {
        var p = ToScreen(a, Req(a, "x"), Req(a, "y"));
        if (Safety.Mode == Mode.Background) return new Result().Text("Background mode: the pointer is not moved.");
        Gate($"移動滑鼠到 {Where(p)}", null, p);
        if (Safety.Mode == Mode.DryRun) return DryRun($"move the pointer to {Where(p)}", p);
        Input.MoveTo(p.X, p.Y);
        return new Result().Text($"Pointer at {Where(p)}.");
    }

    static Result Drag(JsonObject a)
    {
        var p0 = ToScreen(a, Req(a, "from_x"), Req(a, "from_y"));
        var p1 = ToScreen(a, Req(a, "to_x"), Req(a, "to_y"));
        if (Safety.Mode == Mode.Background) throw new ToolError("Drag needs drive mode (set_mode drive).");
        string what = $"拖曳 {Where(p0)} → {Where(p1)}";
        Gate(what, null, p0);
        if (Safety.Mode == Mode.DryRun) return DryRun($"drag from {Where(p0)} to {Where(p1)}", p0);
        Overlay.Status(what, Safety.ModeAccent, p0);
        Input.Drag(p0.X, p0.Y, p1.X, p1.Y, Button(a));
        return new Result().Text($"Dragged {Where(p0)} -> {Where(p1)}.");
    }

    static Result Scroll(JsonObject a)
    {
        POINT p;
        if (Num(a, "x") is { } x && Num(a, "y") is { } y) p = ToScreen(a, x, y);
        else if (_space is not null) p = _space.ToScreen(_space.ImageW / 2.0, _space.ImageH / 2.0);
        else { User32.GetCursorPos(out p); }
        string dir = (Str(a, "direction") ?? "down").ToLowerInvariant();
        int n = Math.Clamp(Int(a, "amount", 3), 1, 30);
        int dx = dir == "right" ? n : dir == "left" ? -n : 0;
        int dy = dir == "down" ? n : dir == "up" ? -n : 0;
        if (dx == 0 && dy == 0) throw new ToolError("direction must be up, down, left or right.");
        string what = $"捲動{(dir switch { "up" => "上", "down" => "下", "left" => "左", _ => "右" })} {n} 格";
        Gate(what, null, p);
        if (Safety.Mode == Mode.DryRun) return DryRun($"scroll {dir} {n} at {Where(p)}", p);
        Overlay.Status(what, Safety.ModeAccent, p);
        if (Safety.Mode == Mode.Background) BackgroundInput.Scroll(p.X, p.Y, dx, dy);
        else Input.Scroll(p.X, p.Y, dx, dy);
        return new Result().Text($"Scrolled {dir} {n} at {Where(p)}.");
    }

    static Result TypeText(JsonObject a)
    {
        var text = Str(a, "text") ?? throw new ToolError("Missing `text`.");
        if (text.Length == 0) return new Result().Text("Nothing to type.");
        if (text.Length > 20000) throw new ToolError("Text too long (max 20000 characters).");
        var focus = Safety.Mode == Mode.Background ? null : Uia.Focused();
        string? risk = focus is { Password: true } ? "要在密碼欄位輸入文字" : null;
        if (risk is null && text.EndsWith('\n')) risk = Safety.RiskOf(focus?.Text);
        string what = $"輸入 {text.Length} 個字";
        Gate(what, risk, null);
        if (Safety.Mode == Mode.DryRun) return DryRun($"type {text.Length} characters", null);
        Overlay.Status(what + "…", Safety.ModeAccent);
        if (Safety.Mode == Mode.Background)
        {
            var w = Str(a, "window") is { Length: > 0 } ws ? Screen.ResolveWindow(ws) : 0;
            BackgroundInput.Type(text, w);
        }
        else Input.Type(text);
        return new Result().Text($"Typed {text.Length} characters.");
    }

    static Result PressKeys(JsonObject a)
    {
        var spec = Str(a, "keys") ?? throw new ToolError("Missing `keys`.");
        var chord = Keys.Parse(spec);
        int repeat = Math.Clamp(Int(a, "repeat", 1), 1, 50);
        string? risk = Safety.RiskOfKeys(chord);
        if (risk is null && chord.Key == 0x0D && chord.Modifiers.Count == 0 && Safety.Mode != Mode.Background)
            risk = Safety.RiskOf(Uia.Focused()?.Text);
        string what = $"按下 {chord.Text}" + (repeat > 1 ? $" ×{repeat}" : "");
        Gate(what, risk, null);
        if (Safety.Mode == Mode.DryRun) return DryRun($"press {chord.Text} x{repeat}", null);
        Overlay.Status(what, Safety.ModeAccent);
        nint w = Safety.Mode == Mode.Background && Str(a, "window") is { Length: > 0 } ws ? Screen.ResolveWindow(ws) : 0;
        for (int i = 0; i < repeat; i++)
        {
            Safety.ThrowIfStopped();
            if (Safety.Mode == Mode.Background) BackgroundInput.Key(chord, w);
            else Input.Combo(chord);
            if (i + 1 < repeat) Thread.Sleep(40);
        }
        return new Result().Text($"Pressed {chord.Text}" + (repeat > 1 ? $" x{repeat}." : "."));
    }

    static Result Wait(JsonObject a)
    {
        int ms = Math.Clamp(Int(a, "ms", 1000), 0, 15000);
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end)
        {
            Safety.ThrowIfStopped();
            Thread.Sleep((int)Math.Min(50, Math.Max(1, end - Environment.TickCount64)));
        }
        return new Result().Text($"Waited {ms} ms.");
    }

    static Result SetMode(JsonObject a)
    {
        var m = Safety.ParseMode(Str(a, "mode") ?? throw new ToolError("Missing `mode`."));
        if (m == Mode.Drive && Safety.Mode != Mode.Drive && Safety.StartMode != Mode.Drive)
        {
            if (!Safety.Ask("Auto Computer Use", "AI 想切換到「drive」模式：直接控制你的滑鼠和鍵盤。\n\n允許嗎？"))
                throw new ToolError("The user declined switching to drive mode. Stay in the current mode.");
        }
        Safety.Mode = m;
        Overlay.Status("模式：" + m switch { Mode.Drive => "直接操作", Mode.Background => "背景操作", _ => "預覽（不執行）" }, Safety.ModeAccent);
        return new Result().Text($"Mode is now {Safety.ModeName(m)}.");
    }

    // ===================================================================== util

    /// <summary>True when a real click at <paramref name="p"/> would land on this control (not on a window covering it).</summary>
    static bool Reachable(POINT p, Uia.Node node)
    {
        var hit = Uia.At(p.X, p.Y);
        if (hit is null) return false;
        if (node.Name.Length > 0) return hit.Text.Contains(node.Name, StringComparison.Ordinal);
        if (node.AutomationId.Length > 0) return hit.Text.Contains(node.AutomationId, StringComparison.Ordinal);
        return true;
    }

    static string FirstName(string hitText)
    {
        foreach (var part in hitText.Split(" | "))
            if (part.Trim().Length > 0) return Short(part.Trim(), 40);
        return "";
    }

    static string Short(string s, int max = 48) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
