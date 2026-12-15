using System.Text;
using AutoComputerUse;

Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });

string? logDir = null;
for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
    switch (a)
    {
        case "-h" or "--help" or "/?":
            PrintHelp();
            return 0;
        case "-v" or "--version":
            Console.WriteLine($"{McpServer.Name} {McpServer.Version}");
            return 0;
        case "--config":
            PrintConfig();
            return 0;
        case "--mode":
            Safety.Mode = Safety.StartMode = Safety.ParseMode(Next());
            break;
        case "--dry-run":
            Safety.Mode = Safety.StartMode = Mode.DryRun;
            break;
        case "--background":
            Safety.Mode = Safety.StartMode = Mode.Background;
            break;
        case "--no-confirm":
            Safety.ConfirmRisky = false;
            break;
        case "--no-overlay":
            Overlay.Enabled = false;
            break;
        case "--no-hooks":
            Overlay.HooksEnabled = false;
            break;
        case "--instant-mouse":
            Input.InstantMouse = true;
            break;
        case "--no-log":
            RunLog.Enabled = false;
            break;
        case "--log-dir":
            logDir = Next();
            break;
        default:
            Console.Error.WriteLine($"Unknown option {a}. Try --help.");
            return 2;
    }
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("auto-computer-use runs on Windows 10/11 only.");
    return 1;
}

// Double-clicked from Explorer: there is no MCP client on stdin, so explain how to connect instead of hanging.
if (!Console.IsInputRedirected)
{
    Console.OutputEncoding = Encoding.UTF8;
    PrintHelp();
    Console.WriteLine();
    PrintConfig();
    Console.WriteLine();
    Console.WriteLine("按任意鍵關閉… / Press any key to close…");
    try { Console.ReadKey(true); } catch { }
    return 0;
}

// Manifest already declares PerMonitorV2; this is a fallback for odd launch paths.
User32.SetProcessDpiAwarenessContext(-4);
Misc.timeBeginPeriod(1); // 1 ms timer resolution for smooth pointer motion

RunLog.Open(logDir);
Overlay.Start();
Log.Info($"{McpServer.Name} {McpServer.Version} ready (mode {Safety.ModeName(Safety.Mode)}){(RunLog.Path_ is { } p ? ", log " + p : "")}");

new McpServer().Run();
return 0;

static void PrintHelp()
{
    Console.WriteLine($"""
        {McpServer.Name} {McpServer.Version} — local Windows computer-use MCP server (stdio)

        讓 Claude / Cursor / Codex 等 MCP 用戶端看見並操作這台 Windows 電腦。
        Lets any MCP client see and operate this Windows PC.

        Options:
          --mode drive|background|dry_run   Start mode (default: drive)
          --dry-run / --background          Shortcuts for --mode
          --no-confirm                      Don't ask before risky actions (send/delete/buy...)
          --no-overlay                      Hide the on-screen status capsule and click ripples
          --no-hooks                        Disable Esc×2 emergency stop and user-activity pause
          --instant-mouse                   Teleport the pointer instead of gliding
          --log-dir <dir>                   Where to write timing logs (default %LOCALAPPDATA%\auto-computer-use\runs)
          --no-log                          Don't write timing logs
          --config                          Print MCP client config for this exe
          --version
        """);
}

static void PrintConfig()
{
    var exe = Environment.ProcessPath ?? "auto-computer-use.exe";
    var jsonPath = exe.Replace("\\", "\\\\");
    Console.WriteLine($$"""
        Claude Desktop (claude_desktop_config.json) / Cursor (mcp.json):
        {
          "mcpServers": {
            "auto-computer-use": {
              "command": "{{jsonPath}}",
              "args": []
            }
          }
        }

        Claude Code:
          claude mcp add auto-computer-use -- "{{exe}}"
        """);
}
