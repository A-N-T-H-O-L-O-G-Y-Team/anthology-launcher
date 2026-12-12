using System.Text;

namespace Anthology.Mo2.Core;

/// <summary>XRay cfg_load runs after user.ltx; never pass player text to a shell or change -ltx.</summary>
public static class GameStartupCommands
{
    public const string ScriptName = "anthology_preset_startup.ltx";
    public const string Hook = "cfg_load anthology_preset_startup";
    private const string Footer = "\r\n" + Hook + "\r\n";
    private static readonly Encoding ScriptEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static string Normalize(string commands)
    {
        if (commands.Length > 256 * 1024) throw new ArgumentException("Список команд слишком большой (максимум 256 КБ).");
        var lines = commands.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var result = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (line.Any(c => char.IsControl(c) && c != '\t')) throw new ArgumentException("Команды содержат управляющие символы.");
            var name = line.Split([' ', '\t'], 2)[0];
            if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new ArgumentException($"Неверное имя консольной команды: {name}. Каждая команда — с новой строки.");
            // Startup cannot recursively load configs, save partial settings, or initiate/stop a session.
            if (name.Equals("cfg_load", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("cfg_load_", StringComparison.OrdinalIgnoreCase)
                || new[] { "cfg_save", "quit", "exit", "start", "load", "disconnect" }.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"Команда {name} не поддерживается в пресете автозапуска. Введите сами параметры вместо загрузки другого cfg.");
            try
            {
                if (ScriptEncoding.GetByteCount(line) > 1023) throw new ArgumentException("Одна команда длиннее лимита движка (1023 байта).");
            }
            catch (EncoderFallbackException ex) { throw new ArgumentException("В команде есть символы, не поддерживаемые консолью Anomaly (Windows-1251).", ex); }
            result.Add(line);
        }
        if (result.Count > 512) throw new ArgumentException("В одном пресете допускается до 512 команд.");
        return string.Join('\n', result);
    }

    public static byte[] WithoutHook(byte[] bytes)
    {
        // Latin1 is a reversible byte mapping: preserve UTF-8/legacy bytes, BOM and original line endings.
        var text = Encoding.Latin1.GetString(bytes);
        text = text.Replace(Footer, string.Empty, StringComparison.Ordinal);
        var lines = text.Split('\n');
        return Encoding.Latin1.GetBytes(string.Join('\n', lines.Where(l => l.TrimEnd('\r') != Hook)));
    }

    public static void Prepare(string gameRoot, string commands, string backupPath, string? userPath = null)
    {
        var normalized = Normalize(commands);
        var user = userPath ?? AnomalyConfigurationManager.ResolveUserLtx(gameRoot);
        if (user is null)
        {
            if (normalized.Length > 0) throw new FileNotFoundException("Для автокоманд нужен user.ltx. Запустите игру один раз и сохраните настройки.");
            return;
        }
        GameConfigurationPresetStore.SafePath(user);
        if (new FileInfo(user).Length > 8 * 1024 * 1024) throw new InvalidDataException("user.ltx превышает 8 МБ.");
        var original = File.ReadAllBytes(user);
        var clean = WithoutHook(original);
        var script = Path.Combine(Path.GetDirectoryName(user)!, ScriptName);
        GameConfigurationPresetStore.SafePath(script);
        if (normalized.Length > 0 && (original.AsSpan().StartsWith(Encoding.Unicode.GetPreamble())
            || original.AsSpan().StartsWith(Encoding.BigEndianUnicode.GetPreamble()) || original.Contains((byte)0)))
            throw new InvalidDataException("Автокоманды требуют user.ltx в UTF-8 или Windows-1251, а не UTF-16. Файл не изменён.");
        var nextUser = normalized.Length == 0 ? clean : clean.Concat(Encoding.ASCII.GetBytes(Footer)).ToArray();
        var nextScript = normalized.Length == 0 ? [] : ScriptEncoding.GetBytes(normalized.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n");
        var scriptExists = File.Exists(script);
        if (scriptExists && new FileInfo(script).Length > 1024 * 1024) throw new InvalidDataException("Файл автокоманд превышает допустимый размер.");
        var previousScript = scriptExists ? File.ReadAllBytes(script) : [];
        var changeUser = !nextUser.AsSpan().SequenceEqual(original);
        var changeScript = !nextScript.AsSpan().SequenceEqual(previousScript) || (!scriptExists && normalized.Length > 0);
        if (changeUser) GameConfigurationPresetStore.WriteBytes(backupPath, original, true);
        try
        {
            if (changeScript) GameConfigurationPresetStore.WriteBytes(script, nextScript, true);
            if (changeUser) GameConfigurationPresetStore.WriteBytes(user, nextUser, true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // user.ltx replacement is atomic. Restore only the script if the second write failed.
            if (changeScript)
            {
                try { GameConfigurationPresetStore.WriteBytes(script, previousScript, true); }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                { throw new IOException($"Не удалось подготовить автокоманды. Копия user.ltx: {backupPath}", new AggregateException(failure, rollback)); }
            }
            throw;
        }
    }
}
