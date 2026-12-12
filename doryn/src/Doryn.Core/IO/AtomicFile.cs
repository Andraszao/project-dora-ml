using System.Text;

namespace Doryn.IO;

/// <summary>
/// The one way DORYN replaces a file on disk (gate 0 refuses any other write call in src/ and tools/). The bytes go to
/// a new temporary file in the target's directory, are flushed through the OS cache to the device
/// (<c>Flush(flushToDisk: true)</c>, fsync on Unix), and only then renamed over the target. A crash leaves the target
/// either complete and old or complete and new, never torn. On failure the temporary file is deleted and the target is
/// untouched.
/// <para>
/// Not done: an fsync of the directory after the rename. .NET can't open a directory as a file without native code,
/// which Doryn.Core refuses, so a crash right after a write can still undo the rename and leave the old version.
/// </para>
/// </summary>
public static class AtomicFile
{
    public static void Write(string path, ReadOnlySpan<byte> bytes) => Write(path, bytes, OpenTemp);

    /// <summary>As <see cref="Write(string, ReadOnlySpan{byte})"/>, with the temporary file's stream supplied (tests use
    /// this to observe the flush).</summary>
    public static void Write(string path, ReadOnlySpan<byte> bytes, Func<string, FileStream> openTemp)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? throw new ArgumentException($"'{path}' has no directory");
        Directory.CreateDirectory(dir);
        string temp = TempPath(full);
        bool created = false;
        try
        {
            using (var stream = openTemp(temp))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            // Only a file this call created is ours to delete (CreateNew fails if the name was taken).
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the original error matters more */ }
            }
            throw;
        }
    }

    public static void WriteText(string path, string text) => Write(path, new UTF8Encoding(false).GetBytes(text));

    /// <summary>A fresh hidden name beside the target, so the rename stays within one file system.</summary>
    public static string TempPath(string full) =>
        Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");

    /// <summary>CreateNew: never opens an existing file or follows a link planted at the temporary name.</summary>
    public static FileStream OpenTemp(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
}
