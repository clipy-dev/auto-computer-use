using System.Text;

namespace AutoComputerUse;

/// <summary>
/// Windows UI Automation through raw COM vtable calls (no interop assemblies, NativeAOT-safe).
/// Lets the model read controls as text and press / fill them without touching the real pointer.
/// </summary>
public static unsafe class Uia
{
    // ---------------------------------------------------------------- COM plumbing

    static void** V(nint p) => *(void***)p;

    public static void Release(nint p)
    {
        if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)V(p)[2])(p);
    }

    static nint QI(nint p, Guid iid)
    {
        nint o = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)V(p)[0])(p, &iid, &o);
        return hr < 0 ? 0 : o;
    }

    static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        if ((uint)hr == 0x80040201) throw new ToolError("That element no longer exists (UI changed). Call ui_tree again.");
        throw new ToolError($"{what} failed (HRESULT 0x{hr:X8}).");
    }

    static string TakeBstr(nint b)
    {
        if (b == 0) return "";
        var s = new string((char*)b, 0, (int)Ole.SysStringLen(b));
        Ole.SysFreeString(b);
        return s;
    }

    // IUIAutomation slots
    const int A_GetRootElement = 5, A_ElementFromHandle = 6, A_ElementFromPoint = 7, A_GetFocusedElement = 8,
        A_ControlViewWalker = 14;
    // IUIAutomationElement slots
    const int E_SetFocus = 3, E_GetCurrentPattern = 16, E_ControlType = 21, E_Name = 23, E_HasKeyboardFocus = 26,
        E_IsEnabled = 28, E_AutomationId = 29, E_ClassName = 30, E_IsPassword = 35, E_NativeWindowHandle = 36,
        E_IsOffscreen = 38, E_BoundingRectangle = 43;
    // IUIAutomationTreeWalker slots
    const int T_Parent = 3, T_FirstChild = 4, T_NextSibling = 6;

    static nint _auto, _walker;

    static void Init()
    {
        if (_auto != 0) return;
        Ole.CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
        var clsid = new Guid("e22ad333-b25f-460c-83d0-0581107395c9"); // CUIAutomation8
        var clsidOld = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"); // CUIAutomation
        var iid = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"); // IUIAutomation
        nint a = 0;
        int hr = Ole.CoCreateInstance(&clsid, 0, 1 /* INPROC */, &iid, &a);
        if (hr < 0) hr = Ole.CoCreateInstance(&clsidOld, 0, 1, &iid, &a);
        Check(hr, "UI Automation init");
        _auto = a;
        nint w = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(_auto)[A_ControlViewWalker])(_auto, &w), "ControlViewWalker");
        _walker = w;
    }

    // ---------------------------------------------------------------- element basics

    static string Str(nint el, int slot)
    {
        nint b = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(el)[slot])(el, &b);
        return hr < 0 ? "" : TakeBstr(b);
    }

    static int Int(nint el, int slot)
    {
        int v = 0;
        ((delegate* unmanaged[Stdcall]<nint, int*, int>)V(el)[slot])(el, &v);
        return v;
    }

    static RECT Rect(nint el)
    {
        RECT r = default;
        ((delegate* unmanaged[Stdcall]<nint, RECT*, int>)V(el)[E_BoundingRectangle])(el, &r);
        return r;
    }

    static nint Walk(nint el, int slot)
    {
        nint o = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)V(_walker)[slot])(_walker, el, &o);
        return hr < 0 ? 0 : o;
    }

    public sealed record Node(int Id, int Depth, string Type, string Name, string AutomationId, string ClassName,
        RECT Rect, bool Enabled, bool Focused, bool Password);

    static readonly Dictionary<int, string> TypeNames = new()
    {
        [50000] = "Button", [50001] = "Calendar", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit",
        [50005] = "Hyperlink", [50006] = "Image", [50007] = "ListItem", [50008] = "List", [50009] = "Menu",
        [50010] = "MenuBar", [50011] = "MenuItem", [50012] = "ProgressBar", [50013] = "RadioButton",
        [50014] = "ScrollBar", [50015] = "Slider", [50016] = "Spinner", [50017] = "StatusBar", [50018] = "Tab",
        [50019] = "TabItem", [50020] = "Text", [50021] = "ToolBar", [50022] = "ToolTip", [50023] = "Tree",
        [50024] = "TreeItem", [50025] = "Custom", [50026] = "Group", [50027] = "Thumb", [50028] = "DataGrid",
        [50029] = "DataItem", [50030] = "Document", [50031] = "SplitButton", [50032] = "Window", [50033] = "Pane",
        [50034] = "Header", [50035] = "HeaderItem", [50036] = "Table", [50037] = "TitleBar", [50038] = "Separator",
        [50039] = "SemanticZoom", [50040] = "AppBar",
    };

    static readonly HashSet<string> Interactive =
    [
        "Button", "CheckBox", "ComboBox", "Edit", "Hyperlink", "ListItem", "MenuItem", "RadioButton", "Slider",
        "Spinner", "TabItem", "TreeItem", "DataItem", "SplitButton", "Document", "Window", "HeaderItem", "ScrollBar",
    ];

    static Node Read(nint el, int id, int depth)
    {
        int ct = Int(el, E_ControlType);
        return new Node(id, depth, TypeNames.TryGetValue(ct, out var t) ? t : $"Type{ct}", Str(el, E_Name),
            Str(el, E_AutomationId), Str(el, E_ClassName), Rect(el), Int(el, E_IsEnabled) != 0,
            Int(el, E_HasKeyboardFocus) != 0, Int(el, E_IsPassword) != 0);
    }

    // ---------------------------------------------------------------- element registry

    static readonly Dictionary<int, (nint ptr, Node node)> Registry = new();
    static int _nextId = 1;

    static void ClearRegistry()
    {
        foreach (var (p, _) in Registry.Values) Release(p);
        Registry.Clear();
        _nextId = 1;
    }

    static nint Lookup(int id, out Node node)
    {
        if (!Registry.TryGetValue(id, out var e))
            throw new ToolError($"Unknown element id {id}. Ids come from the latest ui_tree / ui_find call.");
        node = e.node;
        return e.ptr;
    }

    public static Node Get(int id) { Lookup(id, out var n); return n; }

    // ---------------------------------------------------------------- tree / find

    public sealed record Snapshot(string Root, List<Node> Nodes, bool Truncated);

    public static Snapshot Tree(nint hwnd, int maxDepth, int maxNodes, Func<Node, bool>? filter = null, bool all = false)
    {
        Init();
        ClearRegistry();
        nint root = 0;
        if (hwnd == 0)
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(_auto)[A_GetRootElement])(_auto, &root), "GetRootElement");
        else
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)V(_auto)[A_ElementFromHandle])(_auto, hwnd, &root), "ElementFromHandle");

        var nodes = new List<Node>();
        bool truncated = false;
        var deadline = Environment.TickCount64 + 8000;

        void Visit(nint el, int depth, int shownDepth)
        {
            if (nodes.Count >= maxNodes || Environment.TickCount64 > deadline) { truncated = true; return; }
            var n = Read(el, _nextId, shownDepth);
            bool offscreen = Int(el, E_IsOffscreen) != 0;
            bool show = !offscreen && !n.Rect.IsEmpty &&
                        (all || Interactive.Contains(n.Type) || n.Name.Length > 0 || n.AutomationId.Length > 0) &&
                        (filter is null || filter(n));
            if (show)
            {
                Registry[_nextId] = (el, n);
                _nextId++;
                nodes.Add(n);
            }
            if (depth < maxDepth)
            {
                nint c = Walk(el, T_FirstChild);
                while (c != 0)
                {
                    Visit(c, depth + 1, filter is null && show ? shownDepth + 1 : shownDepth);
                    if (nodes.Count >= maxNodes || Environment.TickCount64 > deadline) { truncated = true; }
                    nint next = truncated ? 0 : Walk(c, T_NextSibling);
                    if (!Registry.Values.Any(v => v.ptr == c)) Release(c);
                    c = next;
                }
            }
        }

        var rootNode = Read(root, 0, 0);
        int start = 0;
        if (hwnd != 0)
        {
            // The window itself becomes id 1.
            Registry[_nextId] = (root, rootNode with { Id = _nextId });
            nodes.Add(rootNode with { Id = _nextId });
            _nextId++;
            start = 1;
        }
        nint child = Walk(root, T_FirstChild);
        while (child != 0)
        {
            Visit(child, 1, start);
            nint next = truncated ? 0 : Walk(child, T_NextSibling);
            if (!Registry.Values.Any(v => v.ptr == child)) Release(child);
            child = next;
        }
        if (hwnd == 0) Release(root);
        return new Snapshot(hwnd == 0 ? "Desktop" : $"{rootNode.Type} \"{rootNode.Name}\"", nodes, truncated);
    }

    public static string Format(Node n, CoordSpace? cs, bool indent = true)
    {
        var sb = new StringBuilder();
        if (indent) sb.Append(' ', n.Depth * 2);
        sb.Append('[').Append(n.Id).Append("] ").Append(n.Type);
        if (n.Name.Length > 0) sb.Append(" \"").Append(Trim(n.Name, 80)).Append('"');
        if (n.AutomationId.Length > 0 && n.AutomationId.Length < 60) sb.Append(" #").Append(n.AutomationId);
        int cx = n.Rect.Left + n.Rect.Width / 2, cy = n.Rect.Top + n.Rect.Height / 2;
        if (cs is not null)
        {
            var (ix, iy) = cs.FromScreen(cx, cy);
            if (cs.InImage(ix, iy)) sb.Append(" @").Append(ix).Append(',').Append(iy);
            else sb.Append(" @screen:").Append(cx).Append(',').Append(cy);
        }
        else sb.Append(" @").Append(cx).Append(',').Append(cy);
        if (!n.Enabled) sb.Append(" (disabled)");
        if (n.Focused) sb.Append(" (focused)");
        if (n.Password) sb.Append(" (password)");
        return sb.ToString();
    }

    static string Trim(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace('\r', ' ');
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ---------------------------------------------------------------- hit test

    public sealed record HitInfo(string Text, bool Password);

    /// <summary>Name of the control at a point plus its two closest ancestors (for the safety gate).</summary>
    public static HitInfo? At(int x, int y)
    {
        try
        {
            Init();
            nint el = 0;
            var pt = new POINT(x, y);
            if (((delegate* unmanaged[Stdcall]<nint, POINT, nint*, int>)V(_auto)[A_ElementFromPoint])(_auto, pt, &el) < 0 || el == 0)
                return null;
            var sb = new StringBuilder();
            bool pwd = Int(el, E_IsPassword) != 0;
            nint cur = el;
            for (int i = 0; i < 3 && cur != 0; i++)
            {
                sb.Append(Str(cur, E_Name)).Append(" | ").Append(Str(cur, E_AutomationId)).Append(" | ");
                nint parent = Walk(cur, T_Parent);
                Release(cur);
                cur = parent;
            }
            Release(cur);
            return new HitInfo(sb.ToString(), pwd);
        }
        catch { return null; }
    }

    public static HitInfo? Focused()
    {
        try
        {
            Init();
            nint el = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(_auto)[A_GetFocusedElement])(_auto, &el) < 0 || el == 0)
                return null;
            var info = new HitInfo(Str(el, E_Name) + " | " + Str(el, E_AutomationId), Int(el, E_IsPassword) != 0);
            Release(el);
            return info;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- patterns

    static readonly Guid IID_Invoke = new("fb377fbe-8ea6-46d5-9c73-6499642d3059");
    static readonly Guid IID_Value = new("a94cd8b1-0844-4cd6-9d2d-640537ab39e9");
    static readonly Guid IID_Toggle = new("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70");
    static readonly Guid IID_SelectionItem = new("a8efa66a-0fda-421a-9194-38021f3578ea");
    static readonly Guid IID_ExpandCollapse = new("619be086-1f4e-4ee4-bafa-210128738730");
    static readonly Guid IID_ScrollItem = new("b488300f-d015-4f19-9c29-bb595e3645ef");
    static readonly Guid IID_LegacyIAccessible = new("828055ad-355b-4435-86d5-3b51c14a9b1b");

    const int P_Invoke = 10000, P_Value = 10002, P_ExpandCollapse = 10005, P_SelectionItem = 10010,
        P_Toggle = 10015, P_ScrollItem = 10017, P_LegacyIAccessible = 10018;

    static nint Pattern(nint el, int patternId, Guid iid)
    {
        nint unk = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)V(el)[E_GetCurrentPattern])(el, patternId, &unk);
        if (hr < 0 || unk == 0) return 0;
        nint p = QI(unk, iid);
        Release(unk);
        return p;
    }

    static bool CallSlot(nint el, int patternId, Guid iid, int slot, string what)
    {
        nint p = Pattern(el, patternId, iid);
        if (p == 0) return false;
        try { Check(((delegate* unmanaged[Stdcall]<nint, int>)V(p)[slot])(p), what); }
        finally { Release(p); }
        return true;
    }

    /// <summary>Activates the control semantically. Returns which mechanism worked, or null.</summary>
    public static string? Invoke(int id)
    {
        var el = Lookup(id, out _);
        if (CallSlot(el, P_Invoke, IID_Invoke, 3, "Invoke")) return "invoke";
        if (CallSlot(el, P_Toggle, IID_Toggle, 3, "Toggle")) return "toggle";
        if (CallSlot(el, P_SelectionItem, IID_SelectionItem, 3, "Select")) return "select";
        if (CallSlot(el, P_ExpandCollapse, IID_ExpandCollapse, 3, "Expand")) return "expand";
        if (CallSlot(el, P_LegacyIAccessible, IID_LegacyIAccessible, 4, "DoDefaultAction")) return "default-action";
        return null;
    }

    public static string Do(int id, string action, string? value)
    {
        var el = Lookup(id, out var node);
        switch (action)
        {
            case "invoke":
            case "press":
                return Invoke(id) ?? throw new ToolError($"[{id}] {node.Type} has no invoke action. Try action \"click\".");
            case "toggle":
                if (!CallSlot(el, P_Toggle, IID_Toggle, 3, "Toggle")) throw new ToolError($"[{id}] is not toggleable.");
                return "toggled";
            case "select":
                if (!CallSlot(el, P_SelectionItem, IID_SelectionItem, 3, "Select")) throw new ToolError($"[{id}] is not selectable.");
                return "selected";
            case "expand":
                if (!CallSlot(el, P_ExpandCollapse, IID_ExpandCollapse, 3, "Expand")) throw new ToolError($"[{id}] cannot expand.");
                return "expanded";
            case "collapse":
                if (!CallSlot(el, P_ExpandCollapse, IID_ExpandCollapse, 4, "Collapse")) throw new ToolError($"[{id}] cannot collapse.");
                return "collapsed";
            case "scroll_into_view":
                if (!CallSlot(el, P_ScrollItem, IID_ScrollItem, 3, "ScrollIntoView")) throw new ToolError($"[{id}] cannot scroll into view.");
                return "scrolled into view";
            case "focus":
                Check(((delegate* unmanaged[Stdcall]<nint, int>)V(el)[E_SetFocus])(el), "SetFocus");
                return "focused";
            case "set_value":
            {
                if (value is null) throw new ToolError("set_value needs `value`.");
                nint p = Pattern(el, P_Value, IID_Value);
                if (p == 0) throw new ToolError($"[{id}] {node.Type} has no editable value. Focus it and use type_text.");
                nint b = Ole.SysAllocString(value);
                try { Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)V(p)[3])(p, b), "SetValue"); }
                finally { Ole.SysFreeString(b); Release(p); }
                return "value set";
            }
            case "get_value":
            {
                nint p = Pattern(el, P_Value, IID_Value);
                if (p == 0) return node.Name;
                nint b = 0;
                try { Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)V(p)[4])(p, &b), "GetValue"); }
                finally { Release(p); }
                return node.Password ? "(password field, hidden)" : TakeBstr(b);
            }
            default:
                throw new ToolError($"Unknown action \"{action}\".");
        }
    }

    /// <summary>Re-reads the live rectangle (controls move).</summary>
    public static RECT LiveRect(int id)
    {
        var el = Lookup(id, out _);
        return Rect(el);
    }
}
