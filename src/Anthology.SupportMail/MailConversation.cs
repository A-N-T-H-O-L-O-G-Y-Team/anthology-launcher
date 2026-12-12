using MailKit;
using MimeKit;
using System.Text.RegularExpressions;

namespace Anthology.SupportMail;

internal sealed record MailFile(string Name, byte[] Data);
internal sealed record MailEntry(string Ticket, string Player, string Title, string MessageId,
    DateTimeOffset Date, bool Outgoing, string Folder, uint UidValidity, UniqueId Uid,
    BodyPartText? Body, IReadOnlyList<BodyPartBasic> Attachments)
{
    internal (string Ticket, string Player) Key => (Ticket, Player);
    internal (string Ticket, string Player, string Id) CacheKey => (Ticket, Player, MessageId);
}

internal static partial class MailConversation
{
    internal const string Prefix = "[Anthology#";
    internal const int MaxFile = 12 * 1024 * 1024;
    internal static readonly HashSet<string> FileTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".log", ".txt", ".ltx", ".xml", ".script", ".cfg", ".ini", ".json", ".zip", ".7z", ".jpg", ".jpeg", ".png", ".webp" };

    [GeneratedRegex(@"^(?:(?:re|fw|fwd):\s*)*\[Anthology#([0-9a-f]{32})\]\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TicketSubject();

    internal static MailEntry? Read(IMessageSummary summary, IMailFolder folder, MailAccount account, bool developer)
    {
        var envelope = summary.Envelope;
        if (envelope?.Subject is null || string.IsNullOrEmpty(envelope.MessageId)) return null;
        var match = TicketSubject().Match(envelope.Subject);
        if (!match.Success) return null;
        var from = envelope.From.Mailboxes.ToArray();
        var to = envelope.To.Mailboxes.ToArray();
        if (from.Length != 1 || to.Length != 1) return null;
        return Describe(match.Groups[1].Value, match.Groups[2].Value, from[0].Address, to[0].Address,
            account.Address, developer, envelope.MessageId, envelope.Date ?? summary.InternalDate ?? DateTimeOffset.MinValue,
            folder.FullName, folder.UidValidity, summary.UniqueId, summary.TextBody ?? summary.HtmlBody,
            summary.Attachments.OfType<BodyPartBasic>().ToArray());
    }

    internal static MailEntry? Describe(string ticket, string title, string from, string to, string account,
        bool developer, string id, DateTimeOffset date, string folder, uint validity, UniqueId uid,
        BodyPartText? body, IReadOnlyList<BodyPartBasic> attachments)
    {
        var outgoing = string.Equals(account, from, StringComparison.OrdinalIgnoreCase);
        var peer = outgoing ? to : from;
        if ((!outgoing && !string.Equals(account, to, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(account, peer, StringComparison.OrdinalIgnoreCase) ||
            (!developer && !string.Equals(peer, MailAccount.Support, StringComparison.OrdinalIgnoreCase))) return null;
        var player = developer ? peer : account;
        return new(ticket.ToLowerInvariant(), player.ToLowerInvariant(), title, id, date, outgoing,
            folder, validity, uid, body, attachments);
    }

    internal static MimeMessage Compose(MailAccount account, string recipient, string ticket, string title,
        string text, MailEntry? parent, IReadOnlyList<MailFile> files)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 240 || title.IndexOfAny(['\r','\n']) >= 0)
            throw new InvalidDataException("Введите тему в одну строку длиной до 240 символов.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32000) throw new InvalidDataException("Введите сообщение длиной до 32 000 символов.");
        if (files.Count > 5 || files.Sum(f => (long)f.Data.Length) > MaxFile)
            throw new InvalidDataException("Можно приложить до пяти файлов общим размером до 12 МБ.");
        var mail = new MimeMessage { Subject = (parent is null ? "" : "Re: ") + Prefix + ticket + "] " + title,
            MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(), Date = DateTimeOffset.Now };
        mail.From.Add(MailboxAddress.Parse(account.Address));
        mail.To.Add(MailboxAddress.Parse(recipient));
        if (parent is not null) { mail.InReplyTo = parent.MessageId; mail.References.Add(parent.MessageId); }
        var body = new BodyBuilder { TextBody = text };
        foreach (var file in files)
        {
            if (!FileTypes.Contains(Path.GetExtension(file.Name))) throw new InvalidDataException("Недопустимый формат вложения.");
            body.Attachments.Add(Path.GetFileName(file.Name), file.Data);
        }
        mail.Body = body.ToMessageBody();
        return mail;
    }
}

