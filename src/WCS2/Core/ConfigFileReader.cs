namespace WCS2.Core;

/// <summary>
/// Size-capped config file reading (audit low): a huge or accidentally
/// replaced config file must fail as a parse error for that file instead of
/// allocating unbounded memory on the game thread. Caps are far above every
/// shipped config (largest race JSON is ~11 KiB).
/// </summary>
internal static class ConfigFileReader
{
    internal const int MaxWcsConfigBytes = 1 * 1024 * 1024;
    internal const int MaxRaceConfigBytes = 1 * 1024 * 1024;
    internal const int MaxItemsConfigBytes = 4 * 1024 * 1024;
    internal const int MaxGamedataBytes = 1 * 1024 * 1024;
    internal const int MaxWeeklyConfigBytes = 1 * 1024 * 1024;
    internal const int MaxRaceFiles = 512;

    internal static string ReadAllTextCapped(string path, int maxBytes)
    {
        var info = new FileInfo(path);
        if (info.Length > maxBytes)
            throw new InvalidDataException(
                $"Config file '{Path.GetFileName(path)}' is {info.Length} bytes, " +
                $"over the {maxBytes}-byte limit; refusing to load it.");
        // Read through a capped stream as well, so a file growing between
        // the length check and the read is still bounded.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > maxBytes)
                throw new InvalidDataException(
                    $"Config file '{Path.GetFileName(path)}' exceeds the {maxBytes}-byte limit; refusing to load it.");
        }
        // Match File.ReadAllText: BOM detection, UTF-8 default.
        using var reader = new StreamReader(
            new MemoryStream(memory.ToArray()), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Restricts player-data files (SQLite DB, WAL/SHM sidecars, backups) to
/// owner-only permissions on Unix (audit low). Best-effort: failures never
/// block startup, backup, or unload.
/// </summary>
internal static class PrivateFilePermissions
{
    internal static bool TryRestrict(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || OperatingSystem.IsWindows())
            return false;
        try
        {
            if (!File.Exists(path)) return false;
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void RestrictDatabaseFiles(string databasePath)
    {
        TryRestrict(databasePath);
        TryRestrict(databasePath + "-wal");
        TryRestrict(databasePath + "-shm");
        TryRestrict(databasePath + "-journal");
    }
}
