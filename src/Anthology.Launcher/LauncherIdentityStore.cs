using System.IO;
using System.Text.Json;

namespace Anthology.Launcher;

/// <summary>Personal identity survives reinstalling or moving an individual game.</summary>
public sealed class LauncherIdentityStore(string directory)
{
    private readonly string _path = Path.Combine(Path.GetFullPath(directory), "identity.json");
    private static bool IsGenerated(string? name) => string.IsNullOrWhiteSpace(name)
        || name.StartsWith("Stalker-", StringComparison.OrdinalIgnoreCase)
           && name[8..].All(char.IsAsciiDigit);

    public (string Nickname, string UserId)? Restore(string? currentNickname)
    {
        if (!IsGenerated(currentNickname)) return null;
        foreach (var path in new[] { _path, _path + ".bak" })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var identity = JsonSerializer.Deserialize<Identity>(File.ReadAllBytes(path));
                if (identity is not null && !IsGenerated(identity.Nickname)
                    && !string.IsNullOrWhiteSpace(identity.UserId)) return (identity.Nickname, identity.UserId);
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    public void Remember(string nickname, string userId)
    {
        if (IsGenerated(nickname) || string.IsNullOrWhiteSpace(userId)) return;
        var identity = new Identity(nickname.Trim(), userId.Trim());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(identity);
        if (File.Exists(_path) && File.ReadAllBytes(_path).AsSpan().SequenceEqual(bytes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            if (File.Exists(_path)) File.Copy(_path, _path + ".bak", true);
            File.Move(temp, _path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private sealed record Identity(string Nickname, string UserId);
}
