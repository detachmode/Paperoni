using Paperoni.Contract;

namespace Paperoni;

internal static class SplashScreen
{
    private const string AnsiReset = "\x1b[0m";

    private static readonly string[] s_banner =
    [
        "███████   ███   ███████  ████████ ███████   █████  ██    █ ███████",
        "██     █ █   █  ██     █ ██       ██     █ █     █ ███   █    █",
        "███████ █     █ ███████  ██       ███████  █     █ ██ █  █    █",
        "██      ███████ ██       ██████   ██   █   █     █ ██  █ █    █",
        "██      █     █ ██       ██       ██    █  █     █ ██   ██    █",
        "██      █     █ ██       ████████ ██     █  █████  ██    █ ███████"
    ];

    private static readonly int s_bannerWidth = s_banner[0].Length;

    public static void Render()
    {
        var windowWidth = GetWindowWidth();
        if (windowWidth < s_bannerWidth)
        {
            Console.WriteLine($"Paperoni v{VersionInfo.Version}");
            Console.WriteLine($"         Sha: {VersionInfo.CommitSha}");
            Console.WriteLine();
            return;
        }

        var leftPad = (windowWidth - s_bannerWidth) / 2;
        string pad = new(' ', leftPad);

        Console.WriteLine();

        for (var i = 0; i < s_banner.Length; i++)
        {
            var t = (float)i / (s_banner.Length - 1);
            Console.Write(GradientAnsi(t));
            Console.WriteLine($"{pad}{s_banner[i]}");
        }

        string sep = new('─', s_bannerWidth);
        const float midT = 0.5f;

        Console.Write(GradientAnsi(midT));
        Console.WriteLine($"{pad}{sep}");

        var version = $"v{VersionInfo.Version}";
        var versionPad = (windowWidth - version.Length) / 2;
        string vPad = new(' ', Math.Max(0, versionPad));
        Console.Write(GradientAnsi(midT));
        Console.Write(vPad);
        Console.WriteLine(version);

        Console.Write(AnsiReset);
        Console.WriteLine();
    }

    private static int GetWindowWidth()
    {
        if (Console.IsOutputRedirected)
        {
            return 0;
        }

        try
        {
            return Math.Max(Console.WindowWidth, 0);
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static string GradientAnsi(float t)
    {
        var r = (int)(200 * (1 - t));
        var g = (int)(80 * (1 - t) + 200 * t);
        var b = (int)(255 * (1 - t) + 220 * t);
        return $"\x1b[38;2;{r};{g};{b}m";
    }
}
