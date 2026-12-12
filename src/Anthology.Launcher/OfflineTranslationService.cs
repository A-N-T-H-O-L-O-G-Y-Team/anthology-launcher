using Anthology.Update.Core;
using System.Diagnostics;
using System.Net.Http;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Anthology.Launcher;

public sealed record OfflineTranslationBatch(string[] Texts, bool Available, string? Error = null);

/// <summary>One bounded, low-priority local worker; no HTTP or shared chat service.</summary>
public sealed class OfflineTranslationService(
    LauncherSettingsStore settings,
    HttpClient httpClient,
    LauncherOperationGate operationGate) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _packGate = new(1, 1);
    private readonly UpdateCoordinator _packUpdater = new(httpClient);
    private readonly CancellationTokenSource _shutdown = new();
    private Process? _worker;
    private long _requestId;
    private bool _disposed;
    private System.Threading.Timer? _idle;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool IsInstalled => FindRoot() is not null;

    private string PackRoot => Path.Combine(settings.DataRoot, "Translations", "Pack");

    private string? FindRoot() => new[]
    {
        PackRoot,
        Path.Combine(AppContext.BaseDirectory, "Translation"),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Translation")),
    }.FirstOrDefault(IsUsablePack);

    private static bool IsUsablePack(string path) => File.Exists(Path.Combine(path, "runtime", "python.exe"))
        && File.Exists(Path.Combine(path, "model", "catalog.json"))
        && (File.Exists(Path.Combine(AppContext.BaseDirectory, "Translation", "worker.py"))
            || File.Exists(Path.Combine(path, "worker.py")));

    public async Task<bool> UpdateModelsAsync(IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;
        await _packGate.WaitAsync(token);
        try
        {
            using var transferLease = operationGate.EnterTransfer();
            var current = settings.Current;
            var source = TranslationPack.ResolveManifestSource(current.ManifestSource);
            var stateRoot = Path.Combine(settings.DataRoot, "Translations", "Updater");
            ProductionTrustAnchor.ValidatePublicKey(current.PublicKeyPath);
            var check = await _packUpdater.CheckWithProgressAsync(source, current.PublicKeyPath,
                current.UpdateChannel, stateRoot, installRoots: null, progress, cancellationToken: token);
            ProductionTrustAnchor.ValidateManifest(check.SignedManifest);
            var package = TranslationPack.Validate(check.SignedManifest);
            var update = check.Packages.Single();

            if (!update.UpdateAvailable && IsUsablePack(PackRoot)
                && package.Files.All(path => File.Exists(PathSafety.ResolveUnderRoot(PackRoot, path))))
                return false;

            var installedRoot = FindRoot();
            if (installedRoot is not null)
            {
                progress?.Report(new UpdateProgress(UpdateStage.Checking, "Сверка установленных моделей перевода"));
                if (string.Equals(await TranslationPack.ReadVersionAsync(installedRoot, package.Files, token),
                        package.Version, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            await _gate.WaitAsync(token);
            try
            {
                if (_worker is { HasExited: false } worker)
                {
                    worker.Kill(entireProcessTree: true);
                    if (!worker.WaitForExit(5000))
                        throw new IOException("Не удалось остановить локальный переводчик для обновления моделей.");
                }
                StopWorker();
                Directory.CreateDirectory(PackRoot);
                var roots = new Dictionary<string, string> { [TranslationPack.InstallRoot] = PackRoot };
                await _packUpdater.ApplyAsync(check with { Packages = [update with { UpdateAvailable = true }] },
                    roots, stateRoot, progress, current.PreferredMirrorProvider, token);
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            _packGate.Release();
        }
    }

    public async Task<OfflineTranslationBatch> TranslateAsync(string language, string[] texts)
    {
        if (_disposed || texts is null || texts.Length is < 1 or > 24 || texts.Any(t => t is null || t.Length > 12000)
            || texts.Sum(t => t.Length) > 48000 || language is not ("ru" or "en" or "de" or "pl" or "fr" or "es" or "zh" or "ja"))
            return new(texts ?? [], false, "invalid-request");
        try
        {
            await _gate.WaitAsync(_shutdown.Token);
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                var token = deadline.Token;
                if (_worker is null || _worker.HasExited)
                {
                    StopWorker();
                    var root = FindRoot();
                    if (root is null) return new(texts, false, "model-not-installed");
                    var start = new ProcessStartInfo(Path.Combine(root, "runtime", "python.exe"))
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = root,
                    };
                    var workerScript = Path.Combine(AppContext.BaseDirectory, "Translation", "worker.py");
                    if (!File.Exists(workerScript)) workerScript = Path.Combine(root,"worker.py");
                    foreach (var argument in new[] { "-u", workerScript, "--model", Path.Combine(root, "model"), "--cache", Path.Combine(settings.DataRoot, "Translations", "cache.sqlite") })
                        start.ArgumentList.Add(argument);
                    start.Environment["PYTHONIOENCODING"] = "utf-8";
                    start.Environment["OPENBLAS_NUM_THREADS"] = "1";
                    start.Environment["HF_HUB_OFFLINE"] = "1";
                    start.Environment["TRANSFORMERS_OFFLINE"] = "1";
                    _worker = Process.Start(start) ?? throw new IOException("Cannot start the offline translator.");
                    _worker.ErrorDataReceived += (_, _) => { };
                    _worker.BeginErrorReadLine();
                    try { _worker.PriorityClass = ProcessPriorityClass.BelowNormal; }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    var readyLine = await _worker.StandardOutput.ReadLineAsync(token);
                    using var ready = JsonDocument.Parse(readyLine ?? throw new IOException("Translator exited at startup."));
                    if (!ready.RootElement.TryGetProperty("ready", out var flag) || !flag.GetBoolean())
                        throw new IOException("Translator is not ready.");
                }
                var id = ++_requestId;
                await _worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, language, texts }, Json).AsMemory(), token);
                await _worker.StandardInput.FlushAsync(token);
                var line = await _worker.StandardOutput.ReadLineAsync(token);
                using var response = JsonDocument.Parse(line ?? throw new IOException("Translator stopped."));
                var body = response.RootElement;
                if (body.GetProperty("id").GetInt64() != id) throw new IOException("Translator response mismatch.");
                var translated = body.GetProperty("texts").Deserialize<string[]>(Json);
                if (translated is null || translated.Length != texts.Length || translated.Any(t => t is null || t.Length > 48000))
                    throw new IOException("Invalid translation batch.");
                if (!_disposed)
                {
                    _idle ??= new System.Threading.Timer(_ =>
                    {
                        if (!_gate.Wait(0)) return;
                        try { StopWorker(); } finally { _gate.Release(); }
                    });
                    _idle.Change(TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                }
                return new(translated, true);
            }
            catch (Exception e) when (e is IOException or JsonException or OperationCanceledException
                or InvalidOperationException or System.ComponentModel.Win32Exception or KeyNotFoundException)
            {
                StopWorker();
                return new(texts, false, _shutdown.IsCancellationRequested ? "stopped" : "worker-failed");
            }
            finally { if (_disposed) _idle?.Dispose(); _gate.Release(); }
        }
        catch (OperationCanceledException) { return new(texts, false, "stopped"); }
    }

    private void StopWorker()
    {
        if (_worker is null) return;
        try { if (!_worker.HasExited) _worker.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _worker.Dispose();
        _worker = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _shutdown.Cancel();
        _idle?.Dispose();
        if (_gate.Wait(0))
        {
            try { StopWorker(); }
            finally { _gate.Release(); }
        }
    }
}
