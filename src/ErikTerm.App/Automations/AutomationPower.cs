using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Automations;

/// <summary>
/// automation_on_battery: whether the computer runs on battery now. Linux: /sys/class/power_supply (a mains supply that
/// is offline, or a battery that discharges); macOS: pmset -g batt; Windows: GetSystemPowerStatus. Null when it can't tell.
/// </summary>
internal static partial class AutomationPower
{
    public static bool? OnBattery()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return Windows();
            if (OperatingSystem.IsMacOS()) return Mac(ToolRunner.Run(["pmset", "-g", "batt"], null, 5000) is { Ok: true } r ? r.Stdout : null);
            return Linux("/sys/class/power_supply");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool? Linux(string root)
    {
        if (!Directory.Exists(root)) return null;
        bool? mains = null, discharging = null;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            string type = Read(dir, "type");
            if (type == "Mains" && Read(dir, "online") is { Length: > 0 } online) mains = (mains ?? false) || online == "1";
            if (type == "Battery" && Read(dir, "status") is { Length: > 0 } status) discharging = (discharging ?? false) || status == "Discharging";
        }
        if (mains is { } plugged) return !plugged;
        return discharging;
    }

    private static string Read(string dir, string file)
    {
        string path = Path.Combine(dir, file);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    /// <summary>pmset -g batt's first line: "Now drawing from 'Battery Power'" or "'AC Power'".</summary>
    internal static bool? Mac(string? pmset) => pmset switch
    {
        null => null,
        _ when pmset.Contains("'Battery Power'", StringComparison.Ordinal) => true,
        _ when pmset.Contains("'AC Power'", StringComparison.Ordinal) => false,
        _ => null,
    };

    [SupportedOSPlatform("windows")]
    private static bool? Windows()
    {
        if (!GetSystemPowerStatus(out var status)) return null;
        return status.ACLineStatus switch { 0 => true, 1 => false, _ => null };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}
