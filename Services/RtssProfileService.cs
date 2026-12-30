using System.Runtime.InteropServices;
using System.Linq;
using System;
using System.Diagnostics;
using System.IO;

namespace EveMultiPreview.Services;

/// <summary>
/// Generates an RTSS (RivaTuner Statistics Server) profile for exefile.exe.
/// Supports: (1) elevated subprocess for auto-install, (2) manual clipboard install.
/// Uses IdleLimitTime for background FPS.
/// </summary>
public static class RtssProfileService
{
    private const string RtssDefaultPath = @"C:\Program Files (x86)\RivaTuner Statistics Server";
    private const string ProfileDirName = "Profiles";
    /// <summary>The profile's file name in RTSS's Profiles folder (the README and the help name it, and a test holds them to this).</summary>
    public const string ProfileFileName = "exefile.exe.cfg";

    /// <summary>Detects if RTSS is installed by looking for RTSS.exe.</summary>
    public static bool IsInstalled()
    {
        var dir = GetInstallDir();
        bool found = dir != null && File.Exists(Path.Combine(dir, "RTSS.exe"));
        Debug.WriteLine($"[RTSS:Detect] {(found ? "✅" : "❌")} RTSS installed: {found}");
        return found;
    }

    /// <summary>Gets the RTSS install directory (checks default + Program Files + registry).</summary>
    public static string? GetInstallDir()
    {
        if (Directory.Exists(RtssDefaultPath)) return RtssDefaultPath;

        // Also check x64 Program Files
        var altPath = @"C:\Program Files\RivaTuner Statistics Server";
        if (Directory.Exists(altPath)) return altPath;

        // Check registry (WOW6432Node for 32-bit RTSS on 64-bit OS)
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Unwinder\RTSS");
            var regPath = key?.GetValue("InstallDir") as string;
            if (!string.IsNullOrEmpty(regPath) && File.Exists(Path.Combine(regPath, "RTSS.exe")))
                return regPath;
        }
        catch { /* registry not available */ }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Unwinder\RTSS");
            var regPath = key?.GetValue("InstallDir") as string;
            if (!string.IsNullOrEmpty(regPath) && File.Exists(Path.Combine(regPath, "RTSS.exe")))
                return regPath;
        }
        catch { /* registry not available */ }

        return null;
    }

    /// <summary>Gets the full path where the RTSS profile should be written.</summary>
    public static string? GetProfilePath()
    {
        var installDir = GetInstallDir();
        if (installDir == null) return null;
        return Path.Combine(installDir, ProfileDirName, ProfileFileName);
    }

    // Only manage the framerate section. Preserve the user's OSD and hook settings.
    public static string GenerateProfileContent(int fpsLimit, string existing = "")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fpsLimit);
        string[] settings = { "Limit=0", "LimitTime=0", "EnableIdleMode=1",
            "IdleModeDetectionDelay=2000", $"IdleLimitTime={(int)Math.Round(1_000_000.0 / fpsLimit)}" };
        var lines = existing.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList();
        if (existing.Length == 0) lines.Clear();
        int section = lines.FindIndex(l => l.Trim().Equals("[Framerate]", StringComparison.OrdinalIgnoreCase));
        if (section < 0)
        {
            section = lines.Count;
            lines.Add("[Framerate]");
        }
        int end = section + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        for (int i = end - 1; i > section; i--)
        {
            var key = lines[i].Split('=', 2)[0].Trim();
            if (settings.Any(entry => entry.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)))
                lines.RemoveAt(i);
        }
        lines.InsertRange(section + 1, settings);
        return string.Join("\r\n", lines) + "\r\n";
    }

    public static bool ProfileMatches(int fps, string content)
    {
        bool inSection = false;
        var values = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in content.Split('\n'))
        {
            var entry = line.Trim();
            if (entry.StartsWith('[')) inSection = entry.Equals("[Framerate]", StringComparison.OrdinalIgnoreCase);
            else if (inSection && entry.Split('=', 2) is [var key, var value])
                values[key.Trim()] = value.Trim();
        }
        return fps > 0 && values.TryGetValue("IdleLimitTime", out var time)
            && int.TryParse(time, out int micros) && micros == (int)Math.Round(1_000_000.0 / fps)
            && values.TryGetValue("EnableIdleMode", out var enabled) && enabled == "1"
            && values.TryGetValue("Limit", out var limit) && limit == "0"
            && values.TryGetValue("LimitTime", out var period) && period == "0";
    }

    public static bool HasMatchingProfile(int fps)
    {
        try { return GetProfilePath() is { } path && File.Exists(path) && ProfileMatches(fps, File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void UpdateProfiles();

    private static (bool success, string message) Refresh(string dir, int fps)
    {
        if (!HasMatchingProfile(fps)) return (false, "RTSS profile verification failed.");
        try
        {
            var servers = Process.GetProcessesByName("RTSS");
            foreach (var server in servers) server.Dispose();
            if (servers.Length == 0)
            {
                using var started = Process.Start(new ProcessStartInfo(Path.Combine(dir, "RTSS.exe")) { UseShellExecute = true });
                if (started == null || started.WaitForExit(750))
                    return (false, "Profile saved, but RTSS did not start.");
            }
            // RTSS SDK: notify existing clients without killing the server.
            var dll = Path.Combine(dir, Environment.Is64BitProcess ? "RTSSHooks64.dll" : "RTSSHooks.dll");
            var library = NativeLibrary.Load(dll);
            try
            {
                var update = NativeLibrary.GetExport(library, "UpdateProfiles");
                Marshal.GetDelegateForFunctionPointer<UpdateProfiles>(update)();
            }
            finally { NativeLibrary.Free(library); }
            return (true, $"RTSS profile saved and refresh requested ({fps} FPS in background).");
        }
        catch (Exception ex)
        {
            return (false, $"Profile saved. Restart RTSS manually. {ex.Message}");
        }
    }

    // Only the FPS preset crosses the elevation boundary. The helper resolves
    // the RTSS installation itself and never takes a path or script as input.
    internal static int WriteElevated(int fps)
    {
        if (fps is not (5 or 10 or 15 or 30 or 60)) return 87;
        try
        {
            WriteProfile(fps);
            return HasMatchingProfile(fps) ? 0 : 13;
        }
        catch (Exception ex) { return ex.HResult; }
    }

    private static void WriteProfile(int fps)
    {
        var path = GetProfilePath() ?? throw new DirectoryNotFoundException("RTSS not found.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var content = GenerateProfileContent(fps, existing);
        var temp = path + "." + Path.GetRandomFileName();
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream))
                writer.Write(content);
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    public static (bool success, string message) GenerateProfile(int fpsLimit)
    {
        var dir = GetInstallDir();
        if (dir == null) return (false, "RTSS not found.");
        if (fpsLimit is not (5 or 10 or 15 or 30 or 60)) return (false, "Invalid FPS preset.");
        try
        {
            if (!HasMatchingProfile(fpsLimit))
            {
                try { WriteProfile(fpsLimit); }
                catch (UnauthorizedAccessException)
                {
                    var start = new ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path."),
                        Arguments = $"--write-rtss-profile {fpsLimit}",
                        Verb = "runas",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var helper = Process.Start(start);
                    if (helper == null || !helper.WaitForExit(15000)) return (false, "RTSS profile write timed out.");
                    if (helper.ExitCode != 0) return (false, $"RTSS profile write failed (0x{helper.ExitCode:X8}).");
                }
            }
            return Refresh(dir, fpsLimit);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}
