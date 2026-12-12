using Anthology.Mo2.Core;
using System.IO;

namespace Anthology.Launcher;

public sealed class AnomalyConfigurationService(
    LauncherSettingsStore settingsStore,
    Mo2IntegrationService mo2,
    LauncherOperationGate operationGate,
    SaveProvenanceService saveProvenance)
{
    public bool UseMo2 { get; set; } = true;
    public bool UseLastLaunchedContext { get; set; } = true;
    private (string? Game, string? Mo2, string? Profile) Context
    {
        get
        {
            var session = UseLastLaunchedContext ? saveProvenance.ConfigurationSession(includeLast: true) : null;
            if (session is { } known && (known.Origin != SaveRuntimeOrigin.ModOrganizer || known.Mo2Root is not null))
                return (known.GameRoot, known.Origin == SaveRuntimeOrigin.ModOrganizer ? known.Mo2Root : null, known.Profile);
            var modpack = UseMo2 && Directory.Exists(settingsStore.Current.ModpackRoot) ? settingsStore.Current.ModpackRoot : null;
            return (settingsStore.Current.GameRoot, modpack, modpack is null ? null : settingsStore.Current.SelectedMo2Profile);
        }
    }
    public string LastLaunchLabel => saveProvenance.ConfigurationSession(includeLast: true) is { } session
        ? session.Origin == SaveRuntimeOrigin.ModOrganizer ? $"MO2 · {session.Profile}" : "Оригинальная Anomaly"
        : "ещё не определён — сначала запустите игру";
    private GameConfigurationPresetStore Presets => new(Path.Combine(settingsStore.DataRoot, "ConfigurationPresets"),
        Context.Mo2, Context.Profile);

    public Task<bool> CaptureGameChangesAsync()
    {
        var session = saveProvenance.ConfigurationSession();
        if (mo2.RuntimeBusy || operationGate.ShouldBlockWindowClose || session is null) return Task.FromResult(false);
        if (session.Value.Origin == SaveRuntimeOrigin.ModOrganizer && session.Value.Mo2Root is null) return Task.FromResult(false);
        var store = new GameConfigurationPresetStore(Path.Combine(settingsStore.DataRoot, "ConfigurationPresets"),
            session.Value.Origin == SaveRuntimeOrigin.ModOrganizer ? session.Value.Mo2Root : null, session.Value.Profile);
        return Task.Run(() => store.CaptureGameChanges(session.Value.GameRoot, scopedOnly: true));
    }

    public Task<(IReadOnlyList<GameConfigurationPresetInfo> Items, bool HasBackup, string ActiveCommands, string ActiveSessionCommands, string? SelectedId, IReadOnlyList<ConfigurationPresetSection> Sections)> LoadPresetsAsync() => Task.Run(() =>
    {
        var context = Context;
        var store = new GameConfigurationPresetStore(Path.Combine(settingsStore.DataRoot, "ConfigurationPresets"), context.Mo2, context.Profile);
        store.ImportBundledPresets();
        var game = context.Game;
        IReadOnlyList<ConfigurationPresetSection> sections = [];
        if (!string.IsNullOrWhiteSpace(game) && Directory.Exists(game))
        {
            try { sections = store.AvailableSections(game); }
            catch (FileNotFoundException) { /* First launch must generate the player's files. */ }
        }
        return (store.List(game), !string.IsNullOrWhiteSpace(game) && store.HasBackup(game),
            string.IsNullOrWhiteSpace(game) ? string.Empty : store.ActiveCommands(game),
            string.IsNullOrWhiteSpace(game) ? string.Empty : store.ActiveSessionCommands(game),
            string.IsNullOrWhiteSpace(game) ? null : store.SelectedId(game), sections);
    });

    public async Task<(string Message, string? SelectedId)> ManagePresetAsync(ConfigurationPresetAction action, string id, string name,
        string commands = "", string sessionCommands = "", IReadOnlyCollection<string>? sections = null)
    {
        if (mo2.RuntimeBusy || operationGate.ShouldBlockWindowClose)
            throw new InvalidOperationException("Закройте игру и MO2; дождитесь завершения обновления.");
        using var lease = operationGate.EnterTransfer();
        var lastSession = saveProvenance.ConfigurationSession(includeLast: true);
        if (UseLastLaunchedContext && action is ConfigurationPresetAction.Create or ConfigurationPresetAction.Replace
            && (lastSession is null || lastSession.Value.Origin == SaveRuntimeOrigin.ModOrganizer
                && (lastSession.Value.Mo2Root is null || lastSession.Value.Profile is null)))
            throw new InvalidOperationException("Сначала запустите нужную игру и закройте её: пресет сохраняет созданные ею файлы настроек.");
        var context = Context;
        var gameRoot = context.Game ?? string.Empty;
        var store = new GameConfigurationPresetStore(Path.Combine(settingsStore.DataRoot, "ConfigurationPresets"), context.Mo2, context.Profile);
        var chosen = sections?.ToArray() ?? [];
        return await Task.Run<(string, string?)>(() =>
        {
            switch (action)
            {
                case ConfigurationPresetAction.Create:
                    var created = store.CreateSections(name, gameRoot, chosen, commands, sessionCommands);
                    return ("Выбранные разделы сохранены для этого профиля.", created.Id);
                case ConfigurationPresetAction.Replace:
                    var replaced = store.ReplaceSections(id, gameRoot, chosen);
                    return ("Выбранные разделы сохранены для этого профиля.", replaced.Id);
                case ConfigurationPresetAction.Rename:
                    store.Rename(id, name);
                    return ("Пресет переименован.", id);
                case ConfigurationPresetAction.SaveCommands:
                    store.SaveCommands(id, commands, sessionCommands);
                    return ("Команды сохранены в пресете. Нажмите «Применить пресет», чтобы использовать их при запуске.", id);
                case ConfigurationPresetAction.Delete:
                    store.Delete(id);
                    return ("Пресет перемещён в ConfigurationPresets/Trash; его можно восстановить из этой папки.", null);
                case ConfigurationPresetAction.Apply:
                    store.ApplySections(id, gameRoot, chosen);
                    return ("Выбранные разделы записаны в текущие файлы. Остальные настройки не изменены.", store.SelectedId(gameRoot));
                case ConfigurationPresetAction.RestoreBackup:
                    store.RestoreBackup(gameRoot);
                    return ("Предыдущие user.ltx и axr_options.ltx восстановлены.", store.SelectedId(gameRoot));
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        });
    }

    public Task<AnomalyConfigurationSnapshot> LoadAsync() => Task.Run(() =>
        AnomalyConfigurationManager.Load(
            Context.Game, Context.Mo2, Context.Profile));

    public Task<AnomalyConfigurationWriteResult> SaveAsync(AnomalyConfigurationSnapshot snapshot)
    {
        if (mo2.RuntimeBusy)
        {
            return Task.FromResult(new AnomalyConfigurationWriteResult(
                false,
                "Закройте Anomaly и Mod Organizer 2 перед изменением настроек"));
        }

        return Task.Run(() => AnomalyConfigurationManager.Save(snapshot));
    }

    public Task<AnomalyConfigurationWriteResult> RestoreLatestBackupAsync(
        AnomalyConfigurationSnapshot snapshot,
        AnomalyConfigurationKind kind)
    {
        if (mo2.RuntimeBusy)
        {
            return Task.FromResult(new AnomalyConfigurationWriteResult(
                false,
                "Закройте Anomaly и Mod Organizer 2 перед восстановлением настроек"));
        }

        var targets = (kind == AnomalyConfigurationKind.Mcm
                ? snapshot.McmSettings
                : snapshot.AnomalySettings)
            .Select(item => item.TargetPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Task.Run(() =>
        {
            if (targets.Length == 0)
            {
                return new AnomalyConfigurationWriteResult(false, "Файлы настроек не найдены");
            }

            var results = targets.Select(AnomalyConfigurationManager.RestoreLatestBackup).ToArray();
            var restored = results.Count(item => item.Success);
            var failed = results.Where(item => !item.Success).ToArray();
            return restored > 0
                ? new AnomalyConfigurationWriteResult(
                    true,
                    failed.Length == 0
                        ? $"Восстановлено файлов настроек: {restored}"
                        : $"Восстановлено файлов: {restored}. Без резервной копии: {failed.Length}")
                : new AnomalyConfigurationWriteResult(false, string.Join(" · ", failed.Select(item => item.Message)));
        });
    }
}

public enum ConfigurationPresetAction { Create, Replace, Rename, Delete, Apply, RestoreBackup, SaveCommands }
