namespace FolderWall.App;

public sealed class AppOptions
{
    public string? PendingAction { get; init; }
    public bool StartMinimized { get; init; }
    public bool AutoStart { get; init; }
    public string? ScreenshotPath { get; init; }

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        string? pending = null;
        string? screenshotPath = null;
        var minimized = false;
        var autoStart = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase))
            {
                autoStart = true;
                minimized = true;
            }
            else if (arg.Equals("--pending-action", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                pending = args[++i].ToLowerInvariant();
            }
            else if (arg.StartsWith("--pending-action=", StringComparison.OrdinalIgnoreCase))
            {
                pending = arg["--pending-action=".Length..].ToLowerInvariant();
            }
            else if (arg.Equals("--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                screenshotPath = args[++i];
            }
            else if (arg.StartsWith("--screenshot=", StringComparison.OrdinalIgnoreCase))
            {
                screenshotPath = arg["--screenshot=".Length..];
            }
        }

        return new AppOptions
        {
            PendingAction = pending,
            StartMinimized = minimized,
            AutoStart = autoStart,
            ScreenshotPath = screenshotPath
        };
    }
}
