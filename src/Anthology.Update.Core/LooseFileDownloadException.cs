namespace Anthology.Update.Core;

/// <summary>Preserves the failed file and source reason for the launcher UI.</summary>
public sealed class LooseFileDownloadException(string relativePath, int attempts, Exception? innerException)
    : InvalidOperationException(
        $"Не удалось скачать файл '{relativePath}' после {attempts} попыток. "
        + (innerException?.Message ?? "Источник не вернул файл."), innerException)
{
    public string RelativePath { get; } = relativePath;
    public int Attempts { get; } = attempts;
}
