using System.Runtime.InteropServices;

namespace AutoComputerUse;

// ---------------------------------------------------------------------------
// Win32 structs. Layouts are for 64-bit Windows (x64 / ARM64).
// ---------------------------------------------------------------------------

[StructLayout(LayoutKind.Sequential)]
public struct POINT
{
    public int X, Y;
    public POINT(int x, int y) { X = x; Y = y; }
}

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;
    public readonly bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    public override readonly string ToString() => $"({Left},{Top} {Width}x{Height})";
}

[StructLayout(LayoutKind.Sequential)]
public struct SIZE { public int cx, cy; }

[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT
{
    public int dx, dy;
    public uint mouseData, dwFlags, time;
    public nint dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct KEYBDINPUT
{
    public ushort wVk, wScan;
    public uint dwFlags, time;
    public nint dwExtraInfo;
}

[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct INPUT
{
    [FieldOffset(0)] public uint type;
    [FieldOffset(8)] public MOUSEINPUT mi;
    [FieldOffset(8)] public KEYBDINPUT ki;
}

[StructLayout(LayoutKind.Sequential)]
public struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth, biHeight;
    public ushort biPlanes, biBitCount;
    public uint biCompression, biSizeImage;
    public int biXPelsPerMeter, biYPelsPerMeter;
    public uint biClrUsed, biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct MONITORINFOEX
{
    public uint cbSize;
    public RECT rcMonitor, rcWork;
    public uint dwFlags;
    public fixed char szDevice[32];
}

[StructLayout(LayoutKind.Sequential)]
public struct GUITHREADINFO
{
    public uint cbSize, flags;
    public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
    public RECT rcCaret;
}

[StructLayout(LayoutKind.Sequential)]
public struct KBDLLHOOKSTRUCT
{
    public uint vkCode, scanCode, flags, time;
    public nint dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MSLLHOOKSTRUCT
{
    public POINT pt;
    public uint mouseData, flags, time;
    public nint dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct WNDCLASSEXW
{
    public uint cbSize, style;
    public nint lpfnWndProc;
    public int cbClsExtra, cbWndExtra;
    public nint hInstance, hIcon, hCursor, hbrBackground, lpszMenuName, lpszClassName, hIconSm;
}

[StructLayout(LayoutKind.Sequential)]
public struct MSG
{
    public nint hwnd;
    public uint message;
    public nint wParam, lParam;
    public uint time;
    public POINT pt;
    public uint lPrivate;
}

[StructLayout(LayoutKind.Sequential)]
public struct BLENDFUNCTION
{
    public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
}

// ---------------------------------------------------------------------------
// P/Invoke. BOOL results are returned as int (non-zero = success).
// ---------------------------------------------------------------------------

internal static unsafe partial class User32
{
    const string L = "user32.dll";

    [LibraryImport(L)] public static partial int GetSystemMetrics(int index);
    [LibraryImport(L)] public static partial nint GetDC(nint hwnd);
    [LibraryImport(L)] public static partial int ReleaseDC(nint hwnd, nint hdc);

    [LibraryImport(L)] public static partial int EnumWindows(delegate* unmanaged<nint, nint, int> cb, nint lParam);
    [LibraryImport(L, EntryPoint = "GetWindowTextW")] public static partial int GetWindowText(nint hwnd, char* buf, int max);
    [LibraryImport(L, EntryPoint = "GetWindowTextLengthW")] public static partial int GetWindowTextLength(nint hwnd);
    [LibraryImport(L, EntryPoint = "GetClassNameW")] public static partial int GetClassName(nint hwnd, char* buf, int max);
    [LibraryImport(L)] public static partial int IsWindowVisible(nint hwnd);
    [LibraryImport(L)] public static partial int IsWindow(nint hwnd);
    [LibraryImport(L)] public static partial int IsIconic(nint hwnd);
    [LibraryImport(L)] public static partial int IsZoomed(nint hwnd);
    [LibraryImport(L)] public static partial int GetWindowRect(nint hwnd, out RECT rect);
    [LibraryImport(L)] public static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport(L)] public static partial nint GetForegroundWindow();
    [LibraryImport(L)] public static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport(L)] public static partial int BringWindowToTop(nint hwnd);
    [LibraryImport(L)] public static partial int ShowWindow(nint hwnd, int cmd);
    [LibraryImport(L)] public static partial int AttachThreadInput(uint from, uint to, int attach);
    [LibraryImport(L)] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport(L, EntryPoint = "GetWindowLongPtrW")] public static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport(L)] public static partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport(L)] public static partial int GetCursorPos(out POINT pt);
    [LibraryImport(L)] public static partial nint WindowFromPoint(POINT pt);
    [LibraryImport(L)] public static partial int ScreenToClient(nint hwnd, ref POINT pt);
    [LibraryImport(L, EntryPoint = "PostMessageW")] public static partial int PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport(L, EntryPoint = "MapVirtualKeyW")] public static partial uint MapVirtualKey(uint code, uint mapType);
    [LibraryImport(L, EntryPoint = "VkKeyScanW")] public static partial short VkKeyScan(ushort ch);
    [LibraryImport(L)] public static partial int GetGUIThreadInfo(uint threadId, GUITHREADINFO* info);
    [LibraryImport(L)] public static partial uint GetDoubleClickTime();

    [LibraryImport(L)] public static partial int EnumDisplayMonitors(nint hdc, nint clip, delegate* unmanaged<nint, nint, RECT*, nint, int> cb, nint lParam);
    [LibraryImport(L, EntryPoint = "GetMonitorInfoW")] public static partial int GetMonitorInfo(nint hmon, MONITORINFOEX* info);
    [LibraryImport(L)] public static partial nint MonitorFromPoint(POINT pt, uint flags);
    [LibraryImport(L)] public static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport(L)] public static partial int PrintWindow(nint hwnd, nint hdc, uint flags);

    [LibraryImport(L, EntryPoint = "RegisterClassExW")] public static partial ushort RegisterClassEx(WNDCLASSEXW* wc);
    [LibraryImport(L, EntryPoint = "CreateWindowExW")]
    public static partial nint CreateWindowEx(uint exStyle, char* cls, char* name, uint style, int x, int y, int w, int h,
        nint parent, nint menu, nint inst, nint param);
    [LibraryImport(L, EntryPoint = "DefWindowProcW")] public static partial nint DefWindowProc(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport(L, EntryPoint = "GetMessageW")] public static partial int GetMessage(MSG* msg, nint hwnd, uint min, uint max);
    [LibraryImport(L)] public static partial int TranslateMessage(MSG* msg);
    [LibraryImport(L, EntryPoint = "DispatchMessageW")] public static partial nint DispatchMessage(MSG* msg);
    [LibraryImport(L, EntryPoint = "PostThreadMessageW")] public static partial int PostThreadMessage(uint tid, uint msg, nint w, nint l);
    [LibraryImport(L)]
    public static partial int UpdateLayeredWindow(nint hwnd, nint hdcDst, POINT* pptDst, SIZE* psize, nint hdcSrc,
        POINT* pptSrc, uint crKey, BLENDFUNCTION* blend, uint flags);
    [LibraryImport(L)] public static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [LibraryImport(L)] public static partial int SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [LibraryImport(L)] public static partial nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [LibraryImport(L)] public static partial int KillTimer(nint hwnd, nint id);

    [LibraryImport(L, EntryPoint = "SetWindowsHookExW")]
    public static partial nint SetWindowsHookEx(int id, delegate* unmanaged<int, nint, nint, nint> proc, nint mod, uint tid);
    [LibraryImport(L)] public static partial nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [LibraryImport(L)] public static partial int UnhookWindowsHookEx(nint hook);

    [LibraryImport(L, EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBox(nint hwnd, string text, string caption, uint type);
    [LibraryImport(L, EntryPoint = "MessageBoxTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBoxTimeout(nint hwnd, string text, string caption, uint type, ushort lang, uint ms);

    [LibraryImport(L)] public static partial int SetProcessDpiAwarenessContext(nint ctx);
    [LibraryImport(L)] public static partial uint GetDpiForWindow(nint hwnd);
}

internal static unsafe partial class Gdi32
{
    const string L = "gdi32.dll";
    [LibraryImport(L)] public static partial nint CreateCompatibleDC(nint hdc);
    [LibraryImport(L)] public static partial nint CreateDIBSection(nint hdc, BITMAPINFOHEADER* bmi, uint usage, void** bits, nint section, uint offset);
    [LibraryImport(L)] public static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport(L)] public static partial int DeleteObject(nint obj);
    [LibraryImport(L)] public static partial int DeleteDC(nint hdc);
    [LibraryImport(L)] public static partial int BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [LibraryImport(L, EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strike, uint charset, uint outPrecision, uint clipPrecision,
        uint quality, uint pitchAndFamily, string face);
    [LibraryImport(L)] public static partial uint SetTextColor(nint hdc, uint color);
    [LibraryImport(L)] public static partial int SetBkMode(nint hdc, int mode);
    [LibraryImport(L, EntryPoint = "GetTextExtentPoint32W", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetTextExtentPoint32(nint hdc, string text, int len, out SIZE size);
    [LibraryImport(L, EntryPoint = "TextOutW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int TextOut(nint hdc, int x, int y, string text, int len);
}

internal static unsafe partial class Kernel32
{
    const string L = "kernel32.dll";
    [LibraryImport(L)] public static partial uint GetCurrentThreadId();
    [LibraryImport(L, EntryPoint = "GetModuleHandleW")] public static partial nint GetModuleHandle(nint name);
    [LibraryImport(L)] public static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport(L, EntryPoint = "QueryFullProcessImageNameW")] public static partial int QueryFullProcessImageName(nint proc, uint flags, char* buf, ref uint size);
    [LibraryImport(L)] public static partial int CloseHandle(nint h);
}

internal static unsafe partial class Misc
{
    [LibraryImport("shcore.dll")] public static partial int GetDpiForMonitor(nint hmon, int type, out uint dpiX, out uint dpiY);
    [LibraryImport("dwmapi.dll")] public static partial int DwmGetWindowAttribute(nint hwnd, uint attr, void* value, uint size);
    [LibraryImport("winmm.dll")] public static partial uint timeBeginPeriod(uint ms);
}

internal static unsafe partial class Ole
{
    [LibraryImport("ole32.dll")] public static partial int CoInitializeEx(nint reserved, uint coinit);
    [LibraryImport("ole32.dll")] public static partial int CoCreateInstance(Guid* clsid, nint outer, uint ctx, Guid* iid, nint* obj);
    [LibraryImport("oleaut32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint SysAllocString(string s);
    [LibraryImport("oleaut32.dll")] public static partial void SysFreeString(nint bstr);
    [LibraryImport("oleaut32.dll")] public static partial uint SysStringLen(nint bstr);
}

internal static class W
{
    // System metrics
    public const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    // Input
    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4,
        MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40,
        MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000, MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4;

    // Messages
    public const uint WM_TIMER = 0x113, WM_APP = 0x8000, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102,
        WM_SYSKEYDOWN = 0x104, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203,
        WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208,
        WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E, WM_QUIT = 0x12;

    // Window styles
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
        WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;
    public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_RESTORE = 9;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    public const uint ULW_ALPHA = 0x2;
    public const int GWL_EXSTYLE = -20;
    public const uint GA_ROOT = 2;

    // GDI
    public const uint SRCCOPY = 0x00CC0020;
    public const uint ANTIALIASED_QUALITY = 4;

    // Hooks
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public const uint LLKHF_INJECTED = 0x10, LLMHF_INJECTED = 0x1;

    // Dialogs
    public const uint MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_DEFBUTTON2 = 0x100, MB_TOPMOST = 0x40000,
        MB_SETFOREGROUND = 0x10000;
    public const int IDYES = 6;

    // DWM
    public const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;

    public const uint MONITOR_DEFAULTTONEAREST = 2;

    public static nint MakeLParam(int lo, int hi) => (nint)(((hi & 0xFFFF) << 16) | (lo & 0xFFFF));
}
