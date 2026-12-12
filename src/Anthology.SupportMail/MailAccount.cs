using System.Security.Cryptography;
using System.Text.Json;
using MimeKit;

namespace Anthology.SupportMail;

internal sealed record MailAccount(string Address, string Password)
{
    internal const string Support = "chenchik.2014@mail.ru";
    internal bool IsGoogle => Address.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
        || Address.EndsWith("@googlemail.com", StringComparison.OrdinalIgnoreCase);
    internal string ImapHost => IsGoogle ? "imap.gmail.com" : "imap.mail.ru";
    internal string SmtpHost => IsGoogle ? "smtp.gmail.com" : "smtp.mail.ru";

    internal static MailAccount Create(string input, string password, bool developer)
    {
        var address = input.Trim();
        if (!MailboxAddress.TryParse(address, out var mailbox) ||
            !string.Equals(address, mailbox.Address, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Введите полный адрес почты.");
        var domain = address[(address.LastIndexOf('@') + 1)..].ToLowerInvariant();
        if (domain is not ("gmail.com" or "googlemail.com" or "mail.ru" or "list.ru" or "bk.ru" or "inbox.ru" or "internet.ru"))
            throw new InvalidDataException("Поддерживаются адреса Gmail и Почты Mail.");
        if (developer != address.Equals(Support, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(developer ? "Подключите ящик поддержки." : "Для проверки со стороны игрока подключите другой ящик.");
        if (string.IsNullOrWhiteSpace(password)) throw new InvalidDataException("Введите пароль приложения.");
        return new(address.ToLowerInvariant(), password.Replace(" ", "").Trim());
    }
}

internal static class MailCredentialStore
{
    private static string PathFor(bool developer) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anthology", "SupportMail",
        developer ? "releaser.dpapi" : "launcher.dpapi");

    internal static MailAccount? Read(bool developer)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(PathFor(developer))) return null;
        var data = ProtectedData.Unprotect(File.ReadAllBytes(PathFor(developer)), null, DataProtectionScope.CurrentUser);
        try
        {
            var a = JsonSerializer.Deserialize<MailAccount>(data);
            return a is null ? null : MailAccount.Create(a.Address, a.Password, developer);
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal static void Save(bool developer, MailAccount account)
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = PathFor(developer);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(account);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            File.Move(temp, path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            File.Delete(temp);
        }
    }

    internal static void Forget(bool developer)
    {
        var path = PathFor(developer);
        if (File.Exists(path)) File.Delete(path);
    }
}

