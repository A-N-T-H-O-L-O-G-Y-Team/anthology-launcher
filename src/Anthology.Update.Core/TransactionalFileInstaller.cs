using System.Text.Json;

namespace Anthology.Update.Core;

public sealed record InstallResult(
    string OperationId,
    int InstalledFiles,
    string JournalPath,
    int DeletedFiles = 0);

public sealed record RollbackResult(string OperationId, int RestoredFiles, string JournalPath);

public sealed record FileTransactionEntry(
    string RelativePath,
    bool TargetExisted,
    string Action = "replace");

public sealed record FileTransactionJournal(
    string OperationId,
    string Status,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<FileTransactionEntry> Files)
{
    // Missing on older journals: they always contained rollback backups.
    public bool BackupCreated { get; init; } = true;
}

public static class TransactionalFileInstaller
{
    private static readonly JsonSerializerOptions JournalJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    // A verified loose-file package can advance its installed version without
    // changing any bytes. Keep a real, empty journal so the coordinator's batch
    // commit/rollback also restores its previous version and managed metadata.
    // Ordinary ApplyAsync still rejects accidentally empty installation lists.
    internal static async Task<InstallResult> RecordUnchangedAsync(
        string stateRoot,
        CancellationToken cancellationToken,
        bool createBackup = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        cancellationToken.ThrowIfCancellationRequested();
        var operationId = $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}-{Guid.NewGuid():N}";
        var operationRoot = Path.Combine(Path.GetFullPath(stateRoot), "transactions", operationId);
        Directory.CreateDirectory(operationRoot);
        var journalPath = Path.Combine(operationRoot, "journal.json");
        await WriteJournalAsync(journalPath, operationId, "completed", [], cancellationToken, createBackup);
        return new InstallResult(operationId, 0, journalPath);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1068:CancellationToken parameters must come last",
        Justification = "Preserve existing positional cancellation-token callers.")]
    public static async Task<InstallResult> ApplyAsync(
        string stagedRoot,
        string targetRoot,
        string stateRoot,
        IEnumerable<string> relativePaths,
        IEnumerable<string>? obsoletePaths = null,
        CancellationToken cancellationToken = default,
        bool createBackup = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        ArgumentNullException.ThrowIfNull(relativePaths);

        var normalizedPaths = relativePaths
            .Select(PathSafety.NormalizeRelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var obsolete = (obsoletePaths ?? [])
            .Select(PathSafety.NormalizeRelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(normalizedPaths, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedPaths.Length == 0 && obsolete.Length == 0)
        {
            throw new ArgumentException("No files were selected for installation or deletion.", nameof(relativePaths));
        }

        foreach (var relativePath in normalizedPaths)
        {
            var source = PathSafety.ResolveUnderRoot(stagedRoot, relativePath);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("Staged file is missing.", source);
            }
        }

        var operationId = $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}-{Guid.NewGuid():N}";
        var operationRoot = Path.Combine(Path.GetFullPath(stateRoot), "transactions", operationId);
        var backupRoot = Path.Combine(operationRoot, "backup");
        var journalPath = Path.Combine(operationRoot, "journal.json");
        Directory.CreateDirectory(operationRoot);
        if (createBackup) Directory.CreateDirectory(backupRoot);

        var applied = new List<FileTransactionEntry>();
        try
        {
            foreach (var relativePath in normalizedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = PathSafety.ResolveUnderRoot(stagedRoot, relativePath);
                var target = PathSafety.ResolveUnderRoot(targetRoot, relativePath);
                var backup = PathSafety.ResolveUnderRoot(backupRoot, relativePath);
                var targetExisted = File.Exists(target);

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (targetExisted && createBackup)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(target, backup, true);
                }

                var temporaryTarget = target + $".anthology-new-{operationId}";
                try
                {
                    File.Copy(source, temporaryTarget, true);
                    File.Move(temporaryTarget, target, true);
                }
                finally
                {
                    if (File.Exists(temporaryTarget)) File.Delete(temporaryTarget);
                }
                applied.Add(new FileTransactionEntry(relativePath, targetExisted, "replace"));
                await WriteJournalAsync(journalPath, operationId, "applying", applied, cancellationToken, createBackup);
            }

            foreach (var relativePath in obsolete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = PathSafety.ResolveUnderRoot(targetRoot, relativePath);
                if (!File.Exists(target))
                {
                    continue;
                }

                var backup = PathSafety.ResolveUnderRoot(backupRoot, relativePath);
                if (createBackup)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(target, backup, true);
                }
                File.Delete(target);
                applied.Add(new FileTransactionEntry(relativePath, true, "delete"));
                await WriteJournalAsync(journalPath, operationId, "applying", applied, cancellationToken, createBackup);
            }

            await WriteJournalAsync(journalPath, operationId, "completed", applied, cancellationToken, createBackup);
            return new InstallResult(
                operationId,
                applied.Count(item => string.Equals(item.Action, "replace", StringComparison.Ordinal)),
                journalPath,
                applied.Count(item => string.Equals(item.Action, "delete", StringComparison.Ordinal)));
        }
        catch
        {
            if (!createBackup)
            {
                await WriteJournalAsync(journalPath, operationId, "failed-without-backup", applied, CancellationToken.None, false);
                throw;
            }
            // A cancelled update must still restore the last known-good installation.
            await RestoreFilesAsync(targetRoot, backupRoot, applied, CancellationToken.None);
            await WriteJournalAsync(journalPath, operationId, "rolled-back", applied, CancellationToken.None);
            throw;
        }
    }

    public static Task<RollbackResult> RollbackAsync(
        string targetRoot,
        string stateRoot,
        string operationId,
        CancellationToken cancellationToken = default) =>
        RollbackCoreAsync(targetRoot, stateRoot, operationId, false, cancellationToken);

    internal static Task<RollbackResult> ResumeRollbackAsync(
        string targetRoot,
        string stateRoot,
        string operationId,
        CancellationToken cancellationToken) =>
        RollbackCoreAsync(targetRoot, stateRoot, operationId, true, cancellationToken);

    private static async Task<RollbackResult> RollbackCoreAsync(
        string targetRoot,
        string stateRoot,
        string operationId,
        bool resume,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        if (!string.Equals(Path.GetFileName(operationId), operationId, StringComparison.Ordinal)
            || operationId is "." or "..")
        {
            throw new ArgumentException("Invalid transaction operation id.", nameof(operationId));
        }

        var operationRoot = Path.Combine(Path.GetFullPath(stateRoot), "transactions", operationId);
        var journalPath = Path.Combine(operationRoot, "journal.json");
        if (!File.Exists(journalPath))
        {
            throw new FileNotFoundException("Update rollback journal was not found.", journalPath);
        }

        FileTransactionJournal journal;
        await using (var stream = new FileStream(
                         journalPath,
                         FileMode.Open,
                         FileAccess.Read,
                         FileShare.Read,
                         32 * 1024,
                         FileOptions.Asynchronous))
        {
            journal = await JsonSerializer.DeserializeAsync<FileTransactionJournal>(
                stream,
                JournalJsonOptions,
                cancellationToken) ?? throw new InvalidDataException("Update rollback journal is invalid.");
        }
        if (!string.Equals(journal.OperationId, operationId, StringComparison.Ordinal) || !journal.BackupCreated)
        {
            throw new InvalidOperationException("This update transaction cannot be rolled back.");
        }
        if (resume && journal.Status == "rolled-back-by-user")
            return new RollbackResult(operationId, journal.Files.Count, journalPath);
        if (journal.Status != "completed")
            throw new InvalidOperationException("This update transaction cannot be rolled back.");

        var backupRoot = Path.Combine(operationRoot, "backup");
        await RestoreFilesAsync(targetRoot, backupRoot, journal.Files, cancellationToken);
        await WriteJournalAsync(
            journalPath,
            operationId,
            "rolled-back-by-user",
            journal.Files,
            cancellationToken);
        return new RollbackResult(operationId, journal.Files.Count, journalPath);
    }

    private static Task WriteJournalAsync(
        string path,
        string operationId,
        string status,
        IReadOnlyList<FileTransactionEntry> files,
        CancellationToken cancellationToken,
        bool createBackup = true)
    {
        var payload = JsonSerializer.Serialize(
            new FileTransactionJournal(operationId, status, DateTimeOffset.UtcNow, files.ToArray()) { BackupCreated = createBackup },
            JournalJsonOptions);
        return File.WriteAllTextAsync(path, payload, cancellationToken);
    }

    private static Task RestoreFilesAsync(
        string targetRoot,
        string backupRoot,
        IReadOnlyList<FileTransactionEntry> applied,
        CancellationToken cancellationToken)
    {
        foreach (var entry in applied.Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = PathSafety.ResolveUnderRoot(targetRoot, entry.RelativePath);
            if (entry.TargetExisted)
            {
                var backup = PathSafety.ResolveUnderRoot(backupRoot, entry.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (OperatingSystem.IsLinux())
                {
                    // A running Linux launcher maps the old inode. Never truncate
                    // it during rollback; atomic replacement is safe for ELF too.
                    var temporary = target + ".restore-" + Guid.NewGuid().ToString("N");
                    try { File.Copy(backup, temporary); File.Move(temporary, target, true); }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                else File.Copy(backup, target, true);
            }
            else if (File.Exists(target))
            {
                File.Delete(target);
            }
        }

        return Task.CompletedTask;
    }
}
