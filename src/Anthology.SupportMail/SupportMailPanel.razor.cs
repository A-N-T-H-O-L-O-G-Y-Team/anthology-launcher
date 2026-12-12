using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using MailKit.Security;
using System.Diagnostics;

namespace Anthology.SupportMail;

public partial class SupportMailPanel : IAsyncDisposable
{
    [Inject] private SupportMailbox Mail { get; set; } = null!;
    [Parameter] public Func<string?>? ChooseFolder { get; set; }
    [Parameter] public Func<string>? DiagnosticZip { get; set; }
    [Parameter] public string VersionInfo { get; set; } = "";
    private readonly CancellationTokenSource _stop = new();
    private Task? _poll;
    private List<MailEntry> _entries = [];
    private readonly Dictionary<(string Ticket, string Player, string Id), string> _bodies = [];
    private readonly List<MailFile> _files = [];
    private (string Ticket, string Player)? _selected;
    private MailEntry? SelectedEntry => _entries.FirstOrDefault(e => e.Key == _selected);
    private string _address = "", _password = "", _title = "", _body = "", _status = "";
    private bool _busy, _remember, _error, _diagnostics, _more, _synced;
    private int _limit = 100, _filesKey;
    private bool CanSend => !string.IsNullOrWhiteSpace(_body) && (SelectedEntry is not null || !string.IsNullOrWhiteSpace(_title));

    protected override async Task OnInitializedAsync()
    {
        _address = Mail.Developer ? MailAccount.Support : "";
        await Run(async () => { Mail.Restore(); if (Mail.Account is not null) await Refresh(); });
        if (!_stop.IsCancellationRequested) _poll = Poll();
    }

    private async Task Run(Func<Task> action, bool background = false)
    {
        if (_busy || _stop.IsCancellationRequested) return;
        _busy = true;
        if (!background) { _error = false; _status = ""; }
        try { await action(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _error = true;
            _status = ex is AuthenticationException ? "Провайдер отклонил вход. Проверьте адрес и пароль приложения."
                : "Почта: " + ex.Message;
        }
        finally { _busy = false; }
    }

    private Task Connect() => Run(async () =>
    {
        await Mail.ConnectAsync(_address, _password, _remember, _stop.Token);
        _password = "";
        await Refresh();
    });

    private Task Disconnect() => Run(() =>
    {
        Mail.Forget(); _entries.Clear(); _bodies.Clear(); _selected = null; _synced = false; _more = false;
        _password = ""; ClearComposer();
        return Task.CompletedTask;
    });

    private Task RefreshClick() => Run(Refresh);
    private Task LoadMore() => Run(async () => { _limit += 100; await Refresh(); });
    private async Task Refresh()
    {
        var result = await Mail.ListAsync(_limit, _stop.Token);
        _entries = result.Entries; _more = result.More; _synced = true;
        await ReadSelected();
    }

    private Task ReadSelected() => Mail.ReadBodiesAsync(_entries.Where(e => e.Key == _selected), _bodies, _stop.Token);
    private Task Select(MailEntry entry) => Run(async () =>
    {
        if (_selected != entry.Key && HasDraft) { _status = "Отправьте или очистите черновик перед сменой обращения."; return; }
        _selected = entry.Key; await ReadSelected();
    });
    private bool HasDraft => _body.Length > 0 || _title.Length > 0 || _files.Count > 0;
    private void NewTicket()
    {
        if (_selected is not null && HasDraft) { _status = "Отправьте или очистите ответ перед созданием обращения."; return; }
        _selected = null; _status = "";
    }

    private async Task Poll()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
                if (Mail.Account is not null && !_busy)
                    await InvokeAsync(async () => { await Run(Refresh, true); StateHasChanged(); });
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private Task PickFiles(InputFileChangeEventArgs args) => Run(async () =>
    {
        var files = args.GetMultipleFiles(5);
        var selected = new List<MailFile>();
        if (files.Count + _files.Count > 5 || files.Sum(f => f.Size) + _files.Sum(f => (long)f.Data.Length) > MailConversation.MaxFile)
            throw new InvalidDataException("Допустимо до 5 файлов общим размером до 12 МБ.");
        foreach (var file in files)
        {
            if (!MailConversation.FileTypes.Contains(Path.GetExtension(file.Name))) throw new InvalidDataException("Недопустимый формат вложения.");
            await using var stream = file.OpenReadStream(MailConversation.MaxFile, _stop.Token);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, _stop.Token);
            selected.Add(new(file.Name, memory.ToArray()));
        }
        _files.AddRange(selected); _filesKey++;
    });

    private Task SaveFile(MailEntry entry, MailKit.BodyPartBasic part) => Run(async () =>
    {
        if (ChooseFolder?.Invoke() is { } folder)
            _status = "Сохранено в " + await Mail.SaveAttachmentAsync(entry, part, folder, _stop.Token);
    });

    private string NewBody() => string.IsNullOrWhiteSpace(VersionInfo) ? _body : _body + "\n\n" + VersionInfo;
    private Task Send() => Run(async () =>
    {
        var parent = SelectedEntry;
        if (_selected is not null && parent is null) throw new InvalidDataException("Обновите список и выберите исходное обращение.");
        var ticket = parent?.Ticket ?? Guid.NewGuid().ToString("N");
        var files = _files.ToList();
        string? temporary = null;
        try
        {
            if (_diagnostics && parent is null && DiagnosticZip is not null)
            {
                temporary = DiagnosticZip();
                if (new FileInfo(temporary).Length + files.Sum(f => (long)f.Data.Length) > MailConversation.MaxFile)
                    throw new InvalidDataException("Диагностика и вложения превышают 12 МБ.");
                files.Add(new(Path.GetFileName(temporary), await File.ReadAllBytesAsync(temporary, _stop.Token)));
            }
            var saved = await Mail.SendAsync(ticket, parent?.Title ?? _title.Trim(), parent is null ? NewBody() : _body, parent, files, _stop.Token);
            ClearComposer(); _selected = (ticket, parent?.Player ?? Mail.Account!.Address);
            _status = saved ? "Письмо отправлено." : "Письмо отправлено. Проверьте копию в папке «Отправленные».";
            try { await Refresh(); }
            catch (Exception) when (!_stop.IsCancellationRequested) { _status += " Список писем можно обновить позже."; }
        }
        finally { if (temporary is not null) { try { File.Delete(temporary); } catch (IOException) { } } }
    });

    private void ClearComposer()
    {
        _body = ""; _title = ""; _files.Clear(); _filesKey++; _diagnostics = false;
    }

    private Task OpenProvider(bool google) => Run(() => OpenUri(google
        ? "https://support.google.com/accounts/answer/185833?hl=ru" : "https://help.mail.ru/mail/login/mailer/"));
    private Task OpenDraft() => Run(() =>
    {
        var title = _title.Length == 0 ? "Баг-репорт Anthology" : _title;
        var body = NewBody();
        if (body.Length > 1200) throw new InvalidDataException("Для открытия почты сократите текст до 1200 символов или подключите ящик.");
        return OpenUri("mailto:" + MailAccount.Support + "?subject=" + Uri.EscapeDataString(MailConversation.Prefix + Guid.NewGuid().ToString("N") + "] " + title)
            + "&body=" + Uri.EscapeDataString(body));
    });
    private static Task OpenUri(string uri)
    {
        using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_poll is not null) await _poll;
        GC.SuppressFinalize(this);
    }
}
