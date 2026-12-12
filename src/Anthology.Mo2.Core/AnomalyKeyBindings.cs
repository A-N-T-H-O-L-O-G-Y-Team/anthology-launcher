using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Anthology.Mo2.Core;

/// <summary>Keyboard definitions and the original game's bind/bind_sec settings.</summary>
public static class AnomalyKeyBindings
{
    public const string Unassigned = "none";

    // DirectInput scan codes and XRay's key_name values, not virtual-key codes.
    // Mouse codes follow xr_level_controller.h: MOUSE_1 = 0xED + 100.
    private static readonly KeyDefinition[] Keys =
    [
        new(1, "kESCAPE", "Esc", "Escape"),
        new(2, "k1", "1", "Digit1"), new(3, "k2", "2", "Digit2"),
        new(4, "k3", "3", "Digit3"), new(5, "k4", "4", "Digit4"),
        new(6, "k5", "5", "Digit5"), new(7, "k6", "6", "Digit6"),
        new(8, "k7", "7", "Digit7"), new(9, "k8", "8", "Digit8"),
        new(10, "k9", "9", "Digit9"), new(11, "k0", "0", "Digit0"),
        new(12, "kMINUS", "−", "Minus"), new(13, "kEQUALS", "=", "Equal"),
        new(14, "kBACK", "Backspace", "Backspace"), new(15, "kTAB", "Tab", "Tab"),
        new(16, "kQ", "Q", "KeyQ"), new(17, "kW", "W", "KeyW"),
        new(18, "kE", "E", "KeyE"), new(19, "kR", "R", "KeyR"),
        new(20, "kT", "T", "KeyT"), new(21, "kY", "Y", "KeyY"),
        new(22, "kU", "U", "KeyU"), new(23, "kI", "I", "KeyI"),
        new(24, "kO", "O", "KeyO"), new(25, "kP", "P", "KeyP"),
        new(26, "kLBRACKET", "[", "BracketLeft"), new(27, "kRBRACKET", "]", "BracketRight"),
        new(28, "kRETURN", "Enter", "Enter"), new(29, "kLCONTROL", "Ctrl (левый)", "ControlLeft"),
        new(30, "kA", "A", "KeyA"), new(31, "kS", "S", "KeyS"),
        new(32, "kD", "D", "KeyD"), new(33, "kF", "F", "KeyF"),
        new(34, "kG", "G", "KeyG"), new(35, "kH", "H", "KeyH"),
        new(36, "kJ", "J", "KeyJ"), new(37, "kK", "K", "KeyK"),
        new(38, "kL", "L", "KeyL"), new(39, "kSEMICOLON", ";", "Semicolon"),
        new(40, "kAPOSTROPHE", "'", "Quote"), new(41, "kGRAVE", "` / Ё", "Backquote"),
        new(42, "kLSHIFT", "Shift (левый)", "ShiftLeft"), new(43, "kBACKSLASH", "\\", "Backslash"),
        new(44, "kZ", "Z", "KeyZ"), new(45, "kX", "X", "KeyX"),
        new(46, "kC", "C", "KeyC"), new(47, "kV", "V", "KeyV"),
        new(48, "kB", "B", "KeyB"), new(49, "kN", "N", "KeyN"),
        new(50, "kM", "M", "KeyM"), new(51, "kCOMMA", ",", "Comma"),
        new(52, "kPERIOD", ".", "Period"), new(53, "kSLASH", "/", "Slash"),
        new(54, "kRSHIFT", "Shift (правый)", "ShiftRight"), new(55, "kMULTIPLY", "Num *", "NumpadMultiply"),
        new(56, "kLMENU", "Alt (левый)", "AltLeft"), new(57, "kSPACE", "Space", "Space"),
        new(58, "kCAPITAL", "Caps Lock", "CapsLock"),
        new(59, "kF1", "F1", "F1"), new(60, "kF2", "F2", "F2"),
        new(61, "kF3", "F3", "F3"), new(62, "kF4", "F4", "F4"),
        new(63, "kF5", "F5", "F5"), new(64, "kF6", "F6", "F6"),
        new(65, "kF7", "F7", "F7"), new(66, "kF8", "F8", "F8"),
        new(67, "kF9", "F9", "F9"), new(68, "kF10", "F10", "F10"),
        new(69, "kNUMLOCK", "Num Lock", "NumLock"), new(70, "kSCROLL", "Scroll Lock", "ScrollLock"),
        new(71, "kNUMPAD7", "Num 7", "Numpad7"), new(72, "kNUMPAD8", "Num 8", "Numpad8"),
        new(73, "kNUMPAD9", "Num 9", "Numpad9"), new(74, "kSUBTRACT", "Num −", "NumpadSubtract"),
        new(75, "kNUMPAD4", "Num 4", "Numpad4"), new(76, "kNUMPAD5", "Num 5", "Numpad5"),
        new(77, "kNUMPAD6", "Num 6", "Numpad6"), new(78, "kADD", "Num +", "NumpadAdd"),
        new(79, "kNUMPAD1", "Num 1", "Numpad1"), new(80, "kNUMPAD2", "Num 2", "Numpad2"),
        new(81, "kNUMPAD3", "Num 3", "Numpad3"), new(82, "kNUMPAD0", "Num 0", "Numpad0"),
        new(83, "kDECIMAL", "Num .", "NumpadDecimal"),
        new(87, "kF11", "F11", "F11"), new(88, "kF12", "F12", "F12"),
        new(100, "kF13", "F13", "F13"), new(101, "kF14", "F14", "F14"), new(102, "kF15", "F15", "F15"),
        new(112, "kKANA", "Kana", "KanaMode"), new(121, "kCONVERT", "Convert", "Convert"),
        new(123, "kNOCONVERT", "NonConvert", "NonConvert"), new(125, "kYEN", "¥", "IntlYen"),
        new(141, "kNUMPADEQUALS", "Num =", "NumpadEqual"),
        new(144, "kCIRCUMFLEX", "^"), new(145, "kAT", "@"), new(146, "kCOLON", ":"),
        new(147, "kUNDERLINE", "_", "IntlRo"), new(148, "kKANJI", "Kanji", "Lang2"),
        new(149, "kSTOP", "Stop"), new(150, "kAX", "AX"), new(151, "kUNLABELED", "Unlabeled"),
        new(156, "kNUMPADENTER", "Num Enter", "NumpadEnter"), new(157, "kRCONTROL", "Ctrl (правый)", "ControlRight"),
        new(179, "kNUMPADCOMMA", "Num ,", "NumpadComma"), new(181, "kDIVIDE", "Num /", "NumpadDivide"),
        new(183, "kSYSRQ", "Print Screen", "PrintScreen"), new(184, "kRMENU", "Alt (правый)", "AltRight"),
        new(197, "kPAUSE", "Pause", "Pause"), new(199, "kHOME", "Home", "Home"),
        new(200, "kUP", "↑", "ArrowUp"), new(201, "kPRIOR", "Page Up", "PageUp"),
        new(203, "kLEFT", "←", "ArrowLeft"), new(205, "kRIGHT", "→", "ArrowRight"),
        new(207, "kEND", "End", "End"), new(208, "kDOWN", "↓", "ArrowDown"),
        new(209, "kNEXT", "Page Down", "PageDown"), new(210, "kINSERT", "Insert", "Insert"),
        new(211, "kDELETE", "Delete", "Delete"), new(219, "kLWIN", "Win (левый)", "MetaLeft"),
        new(220, "kRWIN", "Win (правый)", "MetaRight"), new(221, "kAPPS", "Меню", "ContextMenu"),
        new(337, "mouse1", "Мышь — левая кнопка"), new(338, "mouse2", "Мышь — правая кнопка"),
        new(339, "mouse3", "Мышь — средняя кнопка"), new(340, "mouse4", "Мышь — кнопка 4"),
        new(341, "mouse5", "Мышь — кнопка 5"), new(342, "mouse6", "Мышь — кнопка 6"),
        new(343, "mouse7", "Мышь — кнопка 7"), new(344, "mouse8", "Мышь — кнопка 8"),
    ];

    public static IReadOnlyList<AnomalyConfigurationChoice> GameKeyChoices { get; } =
        new[] { new AnomalyConfigurationChoice(Unassigned, "Не назначено") }
            .Concat(Keys.Select(key => new AnomalyConfigurationChoice(key.Token, key.Label))).ToArray();

    public static IReadOnlyList<AnomalyConfigurationChoice> DikChoices { get; } =
        new[] { new AnomalyConfigurationChoice("0", "Не назначено") }
            .Concat(Keys.Select(key => new AnomalyConfigurationChoice(key.Dik.ToString(CultureInfo.InvariantCulture), key.Label))).ToArray();

    public static string? GameKeyFromBrowserCode(string code) =>
        Keys.FirstOrDefault(key => key.BrowserCode == code)?.Token;

    public static string? DikFromBrowserCode(string code) =>
        Keys.FirstOrDefault(key => key.BrowserCode == code)?.Dik.ToString(CultureInfo.InvariantCulture);

    public static string? DikFromGameKey(string token) =>
        Keys.FirstOrDefault(key => key.Token.Equals(token, StringComparison.OrdinalIgnoreCase))?.Dik.ToString(CultureInfo.InvariantCulture);

    internal static IReadOnlyList<AnomalyConfigurationEntry> Load(
        string path,
        IReadOnlyList<string> lines,
        string? gameRoot,
        string? mo2Root,
        McmConfigurationMetadataCatalog catalog)
    {
        var assets = ReadAssets(gameRoot, mo2Root);
        var definitions = ParseDefinitions(assets.GetValueOrDefault("ui_keybinding.xml"), catalog);
        var defaults = ParseBindings(assets.GetValueOrDefault("default_controls.ltx")?.Split('\n') ?? [], null);
        var bindings = ParseBindings(lines, defaults);
        var declared = definitions.Select(item => item.Action).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Retain custom engine actions present in user.ltx even if the installed
        // menu XML does not expose them. XML also contributes unassigned actions.
        foreach (var pair in bindings)
        {
            var action = pair.Key[(pair.Key.IndexOf('/') + 1)..];
            if (declared.Add(action))
            {
                definitions.Add(new ActionDefinition(action, catalog.TranslateLabel("kb_" + action) ?? Humanize(action),
                    "additional", "Дополнительные клавиши", definitions.Count, false));
            }
        }

        var result = new List<AnomalyConfigurationEntry>();
        foreach (var definition in definitions)
        {
            foreach (var command in new[] { "bind", "bind_sec" })
            {
                var key = command + "/" + definition.Action;
                if (!definition.Authored && !bindings.ContainsKey(key))
                {
                    continue;
                }
                var current = bindings.GetValueOrDefault(key) ?? new BindingValue(Unassigned, -1);
                var secondary = command == "bind_sec";
                var menuPath = definition.Authored ? "control/keybind/" + definition.Group : "control/keybind";
                var choices = GameKeyChoices.Any(choice => choice.Value.Equals(current.Value, StringComparison.OrdinalIgnoreCase))
                    ? GameKeyChoices
                    : GameKeyChoices.Concat([new AnomalyConfigurationChoice(current.Value, current.Value)]).ToArray();
                result.Add(new AnomalyConfigurationEntry
                {
                    Kind = AnomalyConfigurationKind.Anomaly,
                    Category = "control",
                    CategoryDisplayName = "Управление",
                    Key = key,
                    StorageKey = key,
                    Value = current.Value,
                    OriginalValue = current.Value,
                    SourcePath = path,
                    TargetPath = path,
                    StorageSection = string.Empty,
                    StorageFormat = AnomalyConfigurationStorageFormat.KeyboardBinding,
                    LineIndex = current.Line,
                    DisplayName = definition.Label + (secondary ? " — альтернативная" : " — основная"),
                    Description = secondary ? "Альтернативная клавиша действия." : "Основная клавиша действия.",
                    MenuPath = menuPath,
                    MenuDisplayName = definition.Authored ? definition.GroupLabel : "Клавиши",
                    MenuOrder = 202,
                    DisplayOrder = definition.Order * 2 + (secondary ? 1 : 0),
                    ControlType = "game_keybind",
                    DefaultValue = defaults.GetValueOrDefault(key)?.Value ?? Unassigned,
                    Choices = choices,
                });
            }
        }
        return result;
    }

    internal static void Apply(List<string> lines, AnomalyConfigurationEntry entry)
    {
        var parts = (entry.StorageKey ?? entry.Key).Split('/');
        if (parts.Length != 2 || parts[0] is not ("bind" or "bind_sec") || !IsIdentifier(parts[1])
            || !GameKeyChoices.Any(choice => choice.Value.Equals(entry.Value, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"Недопустимая клавиша для {entry.DisplayName ?? entry.Key}");
        }

        var command = entry.Value.Equals(Unassigned, StringComparison.OrdinalIgnoreCase)
            ? (parts[0] == "bind_sec" ? "unbind_sec" : "unbind")
            : parts[0];
        var newLine = command + " " + parts[1]
                      + (command.StartsWith("unbind", StringComparison.Ordinal) ? string.Empty : " " + entry.Value);
        // Place the new instruction after default_controls/unbindall and any
        // previous assignment, so the next game start observes the chosen value.
        // Earlier assignments can have unbound another action through key
        // conflicts. Keep their effects and comments by appending the override;
        // XRay normalizes the binding list when it next saves user.ltx itself.
        lines.Add(newLine);
    }

    internal static bool IsBindingInstruction(string line)
    {
        var first = StripComment(line).Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first?.ToLowerInvariant() is "bind" or "bind_sec" or "unbind" or "unbind_sec";
    }

    private static Dictionary<string, BindingValue> ParseBindings(
        IReadOnlyList<string> lines,
        Dictionary<string, BindingValue>? defaults)
    {
        var values = new Dictionary<string, BindingValue>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < lines.Count; index++)
        {
            var instruction = StripComment(lines[index]).Trim();
            if (instruction.Equals("default_controls", StringComparison.OrdinalIgnoreCase)
                || instruction.Equals("unbindall", StringComparison.OrdinalIgnoreCase))
            {
                values.Clear();
                if (instruction.Equals("default_controls", StringComparison.OrdinalIgnoreCase) && defaults is not null)
                {
                    foreach (var pair in defaults)
                    {
                        values[pair.Key] = pair.Value with { Line = -1 };
                    }
                }
            }
            else if (TryReadInstruction(instruction, out var key, out var value))
            {
                if (!value.Equals(Unassigned, StringComparison.OrdinalIgnoreCase))
                {
                    var action = key[(key.IndexOf('/') + 1)..];
                    foreach (var existing in values.ToArray())
                    {
                        var existingAction = existing.Key[(existing.Key.IndexOf('/') + 1)..];
                        // The Anomaly action table uses _sp or _both for its
                        // actions, so a physical key conflicts across actions.
                        // Both slots of the same action may share a key.
                        if (!action.Equals(existingAction, StringComparison.OrdinalIgnoreCase)
                            && existing.Value.Value.Equals(value, StringComparison.OrdinalIgnoreCase))
                        {
                            values[existing.Key] = existing.Value with { Value = Unassigned };
                        }
                    }
                }
                values[key] = new BindingValue(value, index);
            }
        }
        return values;
    }

    private static bool TryReadInstruction(string line, out string key, out string value)
    {
        key = value = string.Empty;
        var parts = StripComment(line).Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !IsIdentifier(parts[1]))
        {
            return false;
        }
        var command = parts[0].ToLowerInvariant();
        if (command is "unbind" or "unbind_sec")
        {
            key = (command == "unbind" ? "bind/" : "bind_sec/") + parts[1];
            value = Unassigned;
            return true;
        }
        if (command is not ("bind" or "bind_sec") || parts.Length < 3)
        {
            return false;
        }
        key = command + "/" + parts[1];
        value = parts[2];
        return true;
    }

    private static Dictionary<string, string> ReadAssets(string? gameRoot, string? mo2Root)
    {
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            foreach (var archive in McmConfigurationMetadataCatalog.EnumerateDatabaseArchives(gameRoot))
            {
                try
                {
                    using var reader = new XRayDatabaseReader(archive);
                    foreach (var entry in reader.Entries.Where(entry =>
                                 entry.Name.Equals("configs\\ui\\ui_keybinding.xml", StringComparison.OrdinalIgnoreCase)
                                 || entry.Name.Equals("configs\\default_controls.ltx", StringComparison.OrdinalIgnoreCase)))
                    {
                        assets[entry.Name.Replace('\\', '/').Split('/').Last()] = Decode(reader.Read(entry));
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Other archives or loose overrides may still supply the menu.
                }
            }
            ReadLooseAssets(gameRoot, assets);
        }
        if (!string.IsNullOrWhiteSpace(mo2Root))
        {
            var modsRoot = Path.Combine(mo2Root, "mods");
            if (Directory.Exists(modsRoot))
            {
                foreach (var modRoot in McmConfigurationMetadataCatalog.ResolveActiveModRoots(mo2Root, modsRoot))
                {
                    ReadLooseAssets(modRoot, assets);
                }
            }
            ReadLooseAssets(Path.Combine(mo2Root, "overwrite"), assets);
        }
        return assets;
    }

    private static void ReadLooseAssets(string root, Dictionary<string, string> assets)
    {
        foreach (var relative in new[] { "ui/ui_keybinding.xml", "default_controls.ltx" })
        {
            var path = Path.Combine(root, "gamedata", "configs", relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                try
                {
                    assets[Path.GetFileName(path)] = Decode(File.ReadAllBytes(path));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep the last readable source.
                }
            }
        }
    }

    private static List<ActionDefinition> ParseDefinitions(string? xml, McmConfigurationMetadataCatalog catalog)
    {
        var definitions = new List<ActionDefinition>();
        if (string.IsNullOrWhiteSpace(xml))
        {
            return definitions;
        }
        try
        {
            using var text = new StringReader(xml.TrimStart('\uFEFF'));
            using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var document = XDocument.Load(reader);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in document.Descendants("group"))
            {
                var name = group.Attribute("name")?.Value ?? "kb_grp_common";
                var groupId = name.StartsWith("kb_grp_", StringComparison.Ordinal) ? name[7..] : name;
                var groupLabel = catalog.TranslateLabel(name) ?? Humanize(groupId);
                foreach (var command in group.Elements("command"))
                {
                    var action = command.Attribute("exe")?.Value;
                    if (string.IsNullOrWhiteSpace(action) || !IsIdentifier(action) || !seen.Add(action))
                    {
                        continue;
                    }
                    var labelId = command.Attribute("id")?.Value ?? "kb_" + action;
                    definitions.Add(new ActionDefinition(action, catalog.TranslateLabel(labelId) ?? Humanize(action),
                        groupId, groupLabel, definitions.Count, true));
                }
            }
        }
        catch (XmlException)
        {
            // Existing bind commands remain editable even with malformed optional XML.
        }
        return definitions;
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
    }

    private static bool IsIdentifier(string value) => value.Length > 0 && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    private static string Humanize(string value) => value.Replace('_', ' ');
    private static string StripComment(string line) => FindComment(line) is var index && index >= 0 ? line[..index] : line;

    private static int FindComment(string line)
    {
        for (var index = 0; index < line.Length; index++)
        {
            if ((index == 0 || char.IsWhiteSpace(line[index - 1]))
                && (line[index] is ';' or '#' || (line[index] == '/' && index + 1 < line.Length && line[index + 1] == '/')))
            {
                return index;
            }
        }
        return -1;
    }

    private sealed record KeyDefinition(int Dik, string Token, string Label, string? BrowserCode = null);
    private sealed record ActionDefinition(string Action, string Label, string Group, string GroupLabel, int Order, bool Authored);
    private sealed record BindingValue(string Value, int Line);
}
