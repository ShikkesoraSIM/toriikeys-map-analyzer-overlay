using System.Diagnostics;

namespace ManiaMapAnalyzerOverlay.Avalonia.Platform;

internal static class GameProcessNames
{
    private static readonly string[] _names = ["osu!", "osulazer", "Torii", "osu-torii"];

    public static bool IsSupported(string? name) =>
        _names.Contains(name, StringComparer.OrdinalIgnoreCase);

    public static Process[] GetProcesses()
    {
        var result = new List<Process>();
        try
        {
            foreach (string name in _names)
            {
                result.AddRange(Process.GetProcessesByName(name));
            }

            return result.ToArray();
        }
        catch
        {
            foreach (Process process in result)
            {
                process.Dispose();
            }

            throw;
        }
    }
}
