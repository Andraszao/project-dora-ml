using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Doryn.Bench;

/// <summary>One CPU cache as the OS reports it.</summary>
public sealed record CacheLevel(int Level, string Type, long Bytes);

/// <summary>
/// What the benchmark ran on. Cache sizes come from Linux sysfs (cpu0); elsewhere they are unknown (empty), never guessed.
/// </summary>
public sealed record MachineInfo(string Os, string Arch, int LogicalCores, bool Vector256Hardware, bool Vector128Hardware,
                                 IReadOnlyList<CacheLevel> Caches)
{
    public long? CacheBytes(int level) =>
        Caches.Where(c => c.Level == level && c.Type is "Unified" or "Data").Select(c => (long?)c.Bytes).FirstOrDefault();
}

public static class MachineProbe
{
    public const string SysfsCacheRoot = "/sys/devices/system/cpu/cpu0/cache";

    public static MachineInfo Describe() => new(
        RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        Environment.ProcessorCount, Vector256.IsHardwareAccelerated, Vector128.IsHardwareAccelerated, ReadCaches(SysfsCacheRoot));

    /// <summary>Reads index*/{level,type,size}; returns empty when the directory isn't there.</summary>
    public static IReadOnlyList<CacheLevel> ReadCaches(string root)
    {
        if (!Directory.Exists(root)) return [];
        var caches = new List<CacheLevel>();
        foreach (var dir in Directory.EnumerateDirectories(root, "index*").Order(StringComparer.Ordinal))
        {
            try
            {
                int level = int.Parse(File.ReadAllText(Path.Combine(dir, "level")).Trim(), CultureInfo.InvariantCulture);
                string type = File.ReadAllText(Path.Combine(dir, "type")).Trim();
                long? bytes = ParseSize(File.ReadAllText(Path.Combine(dir, "size")).Trim());
                if (bytes is not null) caches.Add(new CacheLevel(level, type, bytes.Value));
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { }
        }
        return caches;
    }

    /// <summary>"48K", "2048K", "16M", "512" → bytes.</summary>
    public static long? ParseSize(string text)
    {
        if (text.Length == 0) return null;
        long unit = char.ToUpperInvariant(text[^1]) switch { 'K' => 1024, 'M' => 1024 * 1024, 'G' => 1024L * 1024 * 1024, _ => 1 };
        string digits = unit == 1 ? text : text[..^1];
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n * unit : null;
    }
}

/// <summary>Process memory: the OS's peak resident set, and the managed heap.</summary>
public static class MemoryProbe
{
    /// <summary>Peak resident set size (VmHWM on Linux), in bytes.</summary>
    public static long PeakWorkingSetBytes()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return p.PeakWorkingSet64;
    }

    public static long WorkingSetBytes()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return p.WorkingSet64;
    }

    public static long ManagedHeapBytes() => GC.GetGCMemoryInfo().HeapSizeBytes;

    public static long AllocatedBytes() => GC.GetTotalAllocatedBytes(precise: true);
}
