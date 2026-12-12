using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using MimeKit.Text;

namespace Anthology.SupportMail;

public sealed class SupportMailbox(bool developer)
{
    internal MailAccount? Account { get; private set; }
    internal bool Developer => developer;
    internal void Restore() => Account ??= MailCredentialStore.Read(developer);

    internal async Task ConnectAsync(string address, string password, bool remember, CancellationToken token)
    {
        var account = MailAccount.Create(address, password, developer);
        using var imap = await OpenImapAsync(account, token);
        await SentFolderAsync(imap, token);
        using var smtp = await OpenSmtpAsync(account, token);
        if (remember) MailCredentialStore.Save(developer, account);
        else Forget();
        Account = account;
    }

    internal void Forget()
    {
        if (OperatingSystem.IsWindows()) MailCredentialStore.Forget(developer);
        Account = null;
    }

    private static async Task<ImapClient> OpenImapAsync(MailAccount account, CancellationToken token)
    {
        var client = new ImapClient { Timeout = 30000 };
        try
        {
            await client.ConnectAsync(account.ImapHost, 993, SecureSocketOptions.SslOnConnect, token);
            await client.AuthenticateAsync(account.Address, account.Password, token);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<SmtpClient> OpenSmtpAsync(MailAccount account, CancellationToken token)
    {
        var client = new SmtpClient { Timeout = 30000 };
        try
        {
            await client.ConnectAsync(account.SmtpHost, 465, SecureSocketOptions.SslOnConnect, token);
            await client.AuthenticateAsync(account.Address, account.Password, token);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<IMailFolder> SentFolderAsync(ImapClient client, CancellationToken token)
    {
        if ((client.Capabilities.Contains(ImapCapability.SpecialUse) || client.Capabilities.Contains(ImapCapability.XList)) &&
            client.GetFolder(SpecialFolder.Sent) is { } sent) return sent;
        var folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], cancellationToken: token);
        return folders.FirstOrDefault(f => f.Attributes.HasFlag(FolderAttributes.Sent)
            || f.Name.Equals("Sent", StringComparison.OrdinalIgnoreCase) || f.Name == "Отправленные")
            ?? throw new InvalidDataException("Провайдер не вернул папку отправленных писем.");
    }

    internal async Task<(List<MailEntry> Entries, bool More)> ListAsync(int limit, CancellationToken token)
    {
        var account = Account ?? throw new InvalidOperationException("Подключите почту.");
        using var client = await OpenImapAsync(account, token);
        var entries = new List<MailEntry>();
        var more = false;
        foreach (var folder in new[] { client.Inbox, await SentFolderAsync(client, token) })
        {
            await folder.OpenAsync(FolderAccess.ReadOnly, token);
            var ids = await folder.SearchAsync(SearchQuery.NotDeleted.And(SearchQuery.SubjectContains(MailConversation.Prefix)), token);
            if (ids.Count == 0) continue;
            more |= ids.Count > limit;
            var summaries = await folder.FetchAsync(ids.TakeLast(limit).ToArray(),
                MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure, token);
            foreach (var summary in summaries)
                if (MailConversation.Read(summary, folder, account, developer) is { } entry) entries.Add(entry);
        }
        return (entries.DistinctBy(e => (e.Key, e.MessageId)).OrderByDescending(e => e.Date).ToList(), more);
    }

    private static async Task<IMailFolder> OpenEntryAsync(ImapClient client, MailEntry entry, CancellationToken token)
    {
        var folder = await client.GetFolderAsync(entry.Folder, token);
        await folder.OpenAsync(FolderAccess.ReadOnly, token);
        if (entry.UidValidity != folder.UidValidity) throw new InvalidDataException("Папка почты изменилась. Обновите список.");
        return folder;
    }

    internal async Task ReadBodiesAsync(IEnumerable<MailEntry> entries, IDictionary<(string Ticket, string Player, string Id), string> cache, CancellationToken token)
    {
        var pending = entries.Where(e => !cache.ContainsKey(e.CacheKey)).ToArray();
        if (pending.Length == 0) return;
        using var client = await OpenImapAsync(Account!, token);
        foreach (var group in pending.GroupBy(e => (e.Folder, e.UidValidity)))
        {
            var folder = await OpenEntryAsync(client, group.First(), token);
            foreach (var entry in group)
            {
                if (entry.Body is null || entry.Body.Octets > 1024 * 1024)
                {
                    cache[entry.CacheKey] = "Полный текст доступен в почтовом ящике.";
                    continue;
                }
                using var part = await folder.GetBodyPartAsync(entry.Uid, entry.Body, token);
                if (part is TextPart text)
                    cache[entry.CacheKey] = text.IsHtml ? new HtmlToText().Convert(text.Text) : text.Text;
            }
        }
    }

    internal async Task<string> SaveAttachmentAsync(MailEntry entry, BodyPartBasic attachment, string directory, CancellationToken token)
    {
        var name = Path.GetFileName(attachment.FileName ?? "attachment");
        if (!MailConversation.FileTypes.Contains(Path.GetExtension(name)) || attachment.Octets > 20 * 1024 * 1024)
            throw new InvalidDataException("Это вложение можно скачать через сайт почты.");
        using var client = await OpenImapAsync(Account!, token);
        var folder = await OpenEntryAsync(client, entry, token);
        using var entity = await folder.GetBodyPartAsync(entry.Uid, attachment, token);
        if (entity is not MimePart { Content: { } content }) throw new InvalidDataException("Пустое вложение.");
        var stem = string.Concat(Path.GetFileNameWithoutExtension(name).Take(100).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var path = Path.Combine(directory, $"Anthology-{Guid.NewGuid():N}-{stem}{Path.GetExtension(name)}");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try { await content.DecodeToAsync(output, token); }
        catch { output.Dispose(); File.Delete(path); throw; }
        return path;
    }

    internal async Task<bool> SendAsync(string ticket, string title, string body, MailEntry? parent,
        IReadOnlyList<MailFile> files, CancellationToken token)
    {
        var account = Account ?? throw new InvalidOperationException("Подключите почту.");
        var recipient = developer ? (parent ?? throw new InvalidOperationException("Выберите обращение.")).Player : MailAccount.Support;
        using var mail = MailConversation.Compose(account, recipient, ticket, title, body, parent, files);
        // Resolve Sent and establish both connections before the irreversible SMTP submission.
        using var imap = await OpenImapAsync(account, token);
        var sent = await SentFolderAsync(imap, token);
        using var smtp = await OpenSmtpAsync(account, token);
        await smtp.SendAsync(mail, token);
        try
        {
            if (!account.IsGoogle)
            {
                await sent.OpenAsync(FolderAccess.ReadWrite, token);
                var existing = await sent.SearchAsync(SearchQuery.HeaderContains("Message-ID", mail.MessageId!), token);
                if (existing.Count == 0) await sent.AppendAsync(mail, MessageFlags.Seen, token);
            }
            return true;
        }
        catch (Exception)
        {
            // The SMTP server already accepted the message. Do not retry delivery.
            return false;
        }
    }
}
