using Anthology.Update.Core;

namespace Anthology.Launcher;

// Shared by both home layouts. A previous success must not mask a failed retry.
public sealed class LauncherUpdateStatus
{
    public UpdateAvailability State { get; private set; }
    public string? Version { get; private set; }
    public string Label => State switch
    {
        UpdateAvailability.Checking => "Проверка обновлений…",
        UpdateAvailability.Available => "Доступно обновление",
        UpdateAvailability.Current => "Обновлений нет",
        UpdateAvailability.RepairRequired => "Требуется восстановление файлов",
        UpdateAvailability.Failed => "Не удалось проверить обновления",
        UpdateAvailability.Cancelled => "Проверка обновлений отменена",
        _ => "Обновления ещё не проверены",
    };

    public void Begin() { State = UpdateAvailability.Checking; Version = null; }
    public void Complete(UpdateCheckResult check)
    {
        ArgumentNullException.ThrowIfNull(check);
        Version = check.SignedManifest.Payload.Version;
        State = check.Packages.Any(item => item.UpdateAvailable && !item.RepairRequired)
            ? UpdateAvailability.Available
            : check.Packages.Any(item => item.RepairRequired) ? UpdateAvailability.RepairRequired
            : UpdateAvailability.Current;
    }
    public void Fail(bool cancelled) { State = cancelled ? UpdateAvailability.Cancelled : UpdateAvailability.Failed; Version = null; }
}

public enum UpdateAvailability { NotChecked, Checking, Available, Current, RepairRequired, Failed, Cancelled }
