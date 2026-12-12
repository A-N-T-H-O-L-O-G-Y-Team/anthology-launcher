namespace Anthology.Update.Core;

public static class AddonArchiveName
{
    public static string Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0
            || Path.GetExtension(name).ToLowerInvariant() is not (".zip" or ".7z" or ".rar"))
            throw new InvalidDataException("Укажите имя файла архива ZIP, 7Z или RAR без пути.");

        try { return PathSafety.NormalizeRelativePath(name); }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Имя файла архива небезопасно.", error);
        }
    }

    public static string ForPublication(string sourceName, string? configuredName)
    {
        var name = Validate(string.IsNullOrWhiteSpace(configuredName) ? sourceName : configuredName.Trim());
        if (!Path.GetExtension(name).Equals(Path.GetExtension(sourceName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Расширение имени файла для загрузки должно совпадать с форматом архива.");
        return name;
    }
}
