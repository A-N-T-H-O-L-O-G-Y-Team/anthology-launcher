using System.Globalization;
using System.Text.RegularExpressions;
using Anthology.Mo2.Core;

namespace Anthology.Launcher;

public enum GameSettingControl
{
    Toggle,
    Slider,
    Select,
    KeyBind,
    Number,
    Text,
}

public sealed record GameSettingChoice(string Value, string Label);

public sealed record GameSettingView(
    string Title,
    string Description,
    string CategoryTitle,
    GameSettingControl Control,
    bool IsFriendly,
    double? Minimum = null,
    double? Maximum = null,
    double? Step = null,
    IReadOnlyList<GameSettingChoice>? Choices = null,
    bool IsReadOnly = false);

public static partial class GameSettingsPresentation
{
    private static readonly IReadOnlyList<GameSettingChoice> DikKeyChoices = MapChoices(AnomalyKeyBindings.DikChoices)!;
    private static readonly IReadOnlyList<GameSettingChoice> GameKeyChoices = MapChoices(AnomalyKeyBindings.GameKeyChoices)!;

    private static readonly IReadOnlyList<GameSettingChoice> DifficultyChoices =
    [
        new("gd_novice", "Новичок"),
        new("gd_stalker", "Сталкер"),
        new("gd_veteran", "Ветеран"),
        new("gd_master", "Мастер"),
    ];

    // Tokens match xrRender_console.cpp in the project's Modded Exes sources.
    // Each command has its own accepted range; sun quality has no "off", while
    // SSAO has no "extreme". Do not use one generic quality list for both.
    private static readonly IReadOnlyList<GameSettingChoice> SunQualityChoices =
    [
        new("st_opt_low", "Низкое"),
        new("st_opt_medium", "Среднее"),
        new("st_opt_high", "Высокое"),
        new("st_opt_ultra", "Максимальное"),
        new("st_opt_extreme", "Экстремальное"),
    ];

    private static readonly IReadOnlyList<GameSettingChoice> SsaoQualityChoices =
    [
        new("st_opt_off", "Выключено"), new("st_opt_low", "Низкое"),
        new("st_opt_medium", "Среднее"), new("st_opt_high", "Высокое"),
        new("st_opt_ultra", "Максимальное"),
    ];

    private static readonly Dictionary<string, string> AnomalyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video/basic/resolution"] = "vid_mode",
        ["video/advanced/ssample"] = "r__supersample",
        ["video/advanced/ssample_list"] = "r3_msaa",
        ["video/advanced/msaa_alphatest"] = "r3_msaa_alphatest",
        ["video/advanced/smaa"] = "r2_smaa",
        ["video/advanced/sun_quality"] = "r2_sun_quality",
        ["video/advanced/sunshafts_quality"] = "r2_sunshafts_quality",
        ["video/advanced/sunshafts_mode"] = "r2_sunshafts_mode",
        ["video/advanced/ssao"] = "r2_ssao",
        ["video/advanced/ssao_mode"] = "r2_ssao_mode",
        ["video/advanced/tf_aniso"] = "r__tf_aniso",
    };

    private static readonly IReadOnlyList<GameSettingChoice> BasLaserPressModes =
    [new("0", "Нажатие"), new("1", "Двойное нажатие"), new("2", "Удержание")];

    private static readonly IReadOnlyList<GameSettingChoice> BasLaserModifierKeys =
    [new("0", "Без модификатора"), new("1", "Shift"), new("2", "Ctrl"), new("3", "Alt")];

    private static readonly Dictionary<string, GameSettingView> Anomaly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["g_game_difficulty"] = Select("Сложность игры", "Влияет на получаемый и наносимый урон.", "Игра", DifficultyChoices),
        ["g_autopickup"] = Toggle("Автоматический подбор", "Подбирать доступные предметы без отдельного подтверждения.", "Игра"),
        ["g_dynamic_music"] = Toggle("Динамическая музыка", "Менять музыку в зависимости от происходящего.", "Игра"),
        ["g_important_save"] = Toggle("Важные сохранения", "Помечать ключевые автоматические сохранения.", "Игра"),
        ["g_crouch_toggle"] = Toggle("Приседание переключателем", "Одно нажатие включает или выключает приседание.", "Игра"),
        ["g_lookout_toggle"] = Toggle("Выглядывание переключателем", "Не требуется удерживать клавишу выглядывания.", "Игра"),
        ["g_freelook_toggle"] = Toggle("Свободный обзор переключателем", "Не требуется удерживать клавишу свободного обзора.", "Игра"),
        ["g_sleep_time"] = Slider("Длительность сна", "Количество часов для стандартного действия сна.", "Игра", 1, 24, 1),
        ["g_hit_pwr_modif"] = Slider("Множитель урона игрока", "Множитель силы попаданий игрока. Стандартное значение — 1.", "Игра", 0.1, 3, 0.1),
        ["vid_mode"] = Select("Разрешение экрана", "Выберите разрешение, поддерживаемое вашим экраном.", "Видео", []),
        ["renderer"] = Select("Рендер", "Графический API, который использует игра.", "Видео",
        [
            new("renderer_r1", "DirectX 8"), new("renderer_r2a", "DirectX 9"),
            new("renderer_r2.5", "DirectX 9 Enhanced"), new("renderer_r3", "DirectX 10"),
            new("renderer_r4", "DirectX 11"),
        ]),
        ["rs_v_sync"] = Toggle("Вертикальная синхронизация", "Убирает разрывы кадра, но может увеличить задержку управления.", "Видео"),
        ["rs_refresh_60hz"] = Toggle("Принудительно 60 Гц", "Использовать частоту 60 Гц. Обычно оставляйте выключенным.", "Видео"),
        ["rs_vis_distance"] = Slider("Дальность видимости", "Общая дальность отрисовки мира.", "Видео", 0.4, 1.5, 0.05),
        ["r2_sun"] = Toggle("Солнце и динамические тени", "Включает освещение и тени от солнца.", "Видео"),
        ["r2_sun_quality"] = Select("Качество солнечных теней", "Качество теней от солнца.", "Видео", SunQualityChoices),
        ["r2_ssao"] = Select("Затенение SSAO", "Контактные тени в углах и местах соприкосновения объектов.", "Видео", SsaoQualityChoices),
        ["r3_msaa"] = Select("Сглаживание MSAA (DirectX 10/11)", "Сглаживание краёв геометрии. Большее число выборок повышает качество и нагрузку.", "Видео",
            [new("st_opt_off", "Выключено"), new("2x", "2×"), new("4x", "4×"), new("8x", "8×")]),
        ["r3_msaa_alphatest"] = Select("Сглаживание прозрачных текстур", "Сглаживание краёв листвы и других текстур с прозрачностью.", "Видео",
            [new("st_opt_off", "Выключено"), new("st_opt_atest_msaa_dx10_0", "DirectX 10.0 — стандартное"), new("st_opt_atest_msaa_dx10_1", "DirectX 10.1 — повышенное качество")]),
        ["r2_smaa"] = Select("Качество SMAA", "Качество сглаживания контуров после отрисовки кадра.", "Видео",
            [new("off", "Выключено"), new("low", "Низкое"), new("medium", "Среднее"), new("high", "Высокое"), new("ultra", "Максимальное")]),
        ["r2_aa"] = Toggle("Сглаживание", "Включает сглаживание старого рендера.", "Видео"),
        ["r__supersample"] = Slider("Суперсэмплинг (DirectX 8/9)", "Сглаживание старых рендеров. Значение 1 отключает дополнительные выборки.", "Видео", 1, 8, 1),
        ["r2_sunshafts_quality"] = Select("Качество солнечных лучей", "Детализация лучей солнца.", "Видео",
            [new("st_opt_low", "Низкое"), new("st_opt_medium", "Среднее"), new("st_opt_high", "Высокое")]),
        ["r2_sunshafts_mode"] = Select("Солнечные лучи", "Метод отрисовки солнечных лучей.", "Видео",
            [new("off", "Выключено"), new("volumetric", "Объёмные"), new("screen_space", "Экранные"), new("combined", "Комбинированные")]),
        ["r2_ssao_mode"] = Select("Метод затенения", "Метод расчёта контактных теней.", "Видео",
            [new("disabled", "Выключено"), new("default", "SSDO"), new("hdao", "HDAO"), new("hbao", "HBAO")]),
        ["r3_minmax_sm"] = Select("Оптимизация карты теней", "Режим оптимизации карты теней.", "Видео",
            [new("off", "Выключено"), new("on", "Включено"), new("auto", "Автоматически"), new("autodetect", "Автоопределение")]),
        ["_preset"] = Select("Профиль качества", "Общий профиль графических настроек.", "Видео",
            [new("Minimum", "Минимальное"), new("Low", "Низкое"), new("Default", "Среднее"), new("High", "Высокое"), new("Extreme", "Максимальное")]),
        ["r_screenshot_mode"] = Select("Формат снимка экрана", "Формат сохранения снимков игры.", "Видео",
            [new("jpg", "JPG"), new("png", "PNG"), new("tga", "TGA")]),
        ["r2_volumetric_lights"] = Toggle("Объёмный свет", "Световые лучи и объёмное освещение.", "Видео"),
        ["r2_steep_parallax"] = Toggle("Глубокий параллакс", "Добавляет глубину совместимым поверхностям.", "Видео"),
        ["r2_detail_bump"] = Toggle("Детальный рельеф", "Дополнительный рельеф мелких текстур.", "Видео"),
        ["r2_dof_enable"] = Toggle("Глубина резкости", "Размытие объектов вне фокуса.", "Видео"),
        ["r3_dynamic_wet_surfaces"] = Toggle("Мокрые поверхности", "Динамический эффект влажных поверхностей.", "Видео"),
        ["r4_enable_tessellation"] = Toggle("Тесселяция", "Повышает детализацию геометрии на совместимом рендере.", "Видео"),
        ["r__tf_aniso"] = Select("Анизотропная фильтрация", "Чёткость текстур под углом.", "Видео",
            [new("1", "Выключено"), new("4", "4×"), new("8", "8×"), new("16", "16×")]),
        ["texture_lod"] = Select("Качество текстур", "Детализация текстур: максимальное качество использует исходное разрешение.", "Видео",
            [new("0", "Максимальное"), new("1", "Высокое"), new("2", "Среднее"), new("3", "Низкое"), new("4", "Минимальное")]),
        ["fov"] = Slider("Угол обзора", "Горизонтальный угол обзора камеры.", "Видео", 55, 120, 1),
        ["hud_fov"] = Slider("Положение оружия", "Угол обзора модели оружия в руках.", "Видео", 0.45, 1, 0.01),
        ["snd_volume_eff"] = Slider("Громкость эффектов", "Громкость звуков игры.", "Звук", 0, 1, 0.05),
        ["snd_volume_music"] = Slider("Громкость музыки", "Громкость фоновой музыки.", "Звук", 0, 1, 0.05),
        ["snd_efx"] = Toggle("Звуковые эффекты EFX", "Эхо и окружение OpenAL.", "Звук"),
        ["snd_acceleration"] = Toggle("Аппаратное ускорение звука", "Использовать аппаратное ускорение OpenAL, если оно доступно.", "Звук"),
        ["snd_targets"] = Slider("Количество источников звука", "Сколько звуков может воспроизводиться одновременно.", "Звук", 32, 512, 32),
        ["snd_cache_size"] = Slider("Кэш звука", "Размер кэша звуковых данных.", "Звук", 32, 512, 32),
        ["mouse_sens"] = Slider("Чувствительность мыши", "Основная чувствительность камеры.", "Управление", 0.01, 0.6, 0.005),
        ["mouse_invert"] = Toggle("Инверсия мыши", "Инвертировать вертикальное движение камеры.", "Управление"),
        ["cam_inert"] = Slider("Инерция камеры", "Плавность движения камеры. Ноль отключает инерцию.", "Управление", 0, 1, 0.01),
        ["hud_draw"] = Toggle("Показывать интерфейс", "Главный игровой HUD.", "Интерфейс"),
        ["hud_crosshair"] = Toggle("Показывать прицел", "Стандартный прицел в центре экрана.", "Интерфейс"),
        ["hud_crosshair_dist"] = Toggle("Расстояние до цели", "Показывать расстояние рядом с прицелом.", "Интерфейс"),
        ["hud_weapon"] = Toggle("Показывать оружие", "Модель оружия от первого лица.", "Интерфейс"),
        ["g_3d_pda"] = Toggle("Трёхмерный КПК", "Показывать КПК в руках персонажа.", "Интерфейс"),
        ["discord_status"] = Toggle("Статус Discord", "Показывать текущую активность игры в Discord.", "Интерфейс"),
    };

    private static readonly Dictionary<string, string> McmModules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["3d_scopes"] = "3D-прицелы",
        ["SortingPlus"] = "Сортировка инвентаря",
        ["aim_stamina"] = "Выносливость при прицеливании",
        ["alarm_wakeup"] = "Будильник",
        ["ammomaker"] = "Изготовление патронов",
        ["anthology_hud_selector"] = "Интерфейс Anthology",
        ["barter"] = "Бартер",
        ["beef_nvg"] = "Приборы ночного видения",
        ["blood_pool"] = "Лужи крови",
        ["body_health_system"] = "Система здоровья частей тела",
        ["exo"] = "Экзоскелеты",
        ["magazines"] = "Магазины оружия",
        ["pda_inter"] = "Интерфейс КПК",
        ["spatial_audio"] = "Пространственный звук",
        ["tactic_compass"] = "Тактический компас",
        ["toxic_air"] = "Токсичный воздух",
        ["zhopa2"] = "Z.H.O.P.A. ALIFE 2.0",
    };

    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enable"] = "включить", ["enabled"] = "включено", ["disable"] = "отключить", ["disabled"] = "отключено",
        ["show"] = "показывать", ["hide"] = "скрывать", ["debug"] = "отладка", ["mode"] = "режим",
        ["volume"] = "громкость", ["brightness"] = "яркость", ["distance"] = "дальность", ["range"] = "диапазон",
        ["speed"] = "скорость", ["duration"] = "длительность", ["chance"] = "вероятность", ["factor"] = "множитель",
        ["power"] = "сила", ["drain"] = "расход", ["recover"] = "восстановление", ["weight"] = "вес",
        ["key"] = "клавиша", ["keybind"] = "назначение клавиши", ["position"] = "положение", ["pos"] = "положение",
        ["size"] = "размер", ["offset"] = "смещение", ["color"] = "цвет", ["blur"] = "размытие",
        ["zoom"] = "увеличение", ["opacity"] = "прозрачность", ["scale"] = "масштаб", ["quality"] = "качество",
        ["sound"] = "звук", ["music"] = "музыка", ["hud"] = "интерфейс", ["weapon"] = "оружие",
        ["player"] = "игрок", ["actor"] = "персонаж", ["npc"] = "NPC", ["max"] = "максимум", ["min"] = "минимум",
    };

    public static GameSettingView For(AnomalyConfigurationEntry entry)
    {
        if (entry.Kind == AnomalyConfigurationKind.Anomaly)
        {
            var leafKey = AnomalyAliases.TryGetValue(entry.Key, out var nativeCommand)
                ? nativeCommand
                : entry.StorageKey ?? entry.Key.Split('/').Last();
            Anomaly.TryGetValue(leafKey, out var known);
            var authoredChoices = ResolveChoices(entry);
            if (leafKey.Equals("vid_mode", StringComparison.OrdinalIgnoreCase))
            {
                authoredChoices = DisplayResolutionCatalog.Choices;
            }
            var anomalyControl = known?.Control == GameSettingControl.Select
                ? GameSettingControl.Select
                : known?.Control == GameSettingControl.Toggle && entry.IsBoolean
                    ? GameSettingControl.Toggle
                : ControlFromMetadata(entry) ?? known?.Control ?? InferControl(entry);
            return new GameSettingView(
                leafKey is "r3_msaa" or "r__supersample" ? known!.Title : entry.DisplayName ?? known?.Title ?? Humanize(leafKey),
                entry.Description ?? known?.Description ?? "Параметр оригинального меню Anomaly.",
                entry.CategoryDisplayName ?? known?.CategoryTitle ?? Humanize(entry.Category),
                anomalyControl,
                true,
                entry.Minimum ?? known?.Minimum,
                entry.Maximum ?? known?.Maximum,
                entry.Step ?? known?.Step,
                authoredChoices ?? known?.Choices,
                anomalyControl == GameSettingControl.Select && (authoredChoices ?? known?.Choices) is not { Count: > 0 });
        }

        var slash = entry.Key.IndexOf('/');
        var option = slash >= 0 ? entry.Key[(slash + 1)..] : entry.Key;
        var module = slash >= 0 ? entry.Key[..slash] : entry.Category;
        var moduleTitle = entry.CategoryDisplayName
                          ?? (McmModules.TryGetValue(module, out var knownTitle) ? knownTitle : Humanize(module));
        var optionTitle = entry.DisplayName ?? Humanize(option.Replace('/', ' '));
        var control = ControlFromMetadata(entry) ?? InferControl(entry);
        var authoredMcmChoices = ResolveChoices(entry);
        return new GameSettingView(
            optionTitle,
            entry.Description ?? $"Настройка модуля «{moduleTitle}». MCM применит её при следующем запуске игры.",
            moduleTitle,
            control,
            true,
            entry.Minimum,
            entry.Maximum,
            entry.Step ?? InferStep(entry.Value),
            authoredMcmChoices,
            control == GameSettingControl.Select && authoredMcmChoices is not { Count: > 0 });
    }

    private static GameSettingControl? ControlFromMetadata(AnomalyConfigurationEntry entry)
    {
        var type = entry.ControlType?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(type))
        {
            if (entry.Kind != AnomalyConfigurationKind.Mcm) return null;
            return entry.Key.ToLowerInvariant() switch
            {
                "bas_lasers/keybind" => GameSettingControl.KeyBind,
                "bas_lasers/modifier" or "bas_lasers/second_key" => GameSettingControl.Select,
                _ => null,
            };
        }

        if (type is "key_bind" or "keybind" or "game_keybind")
        {
            return GameSettingControl.KeyBind;
        }

        if (type == "check" || type.EndsWith(".check", StringComparison.Ordinal))
        {
            return GameSettingControl.Toggle;
        }

        if (type == "track" || type.EndsWith(".track", StringComparison.Ordinal))
        {
            // Modded Exes' track constructor obtains some bounds from the live
            // engine console registry. Those bounds are unavailable to the
            // launcher, but the authored control is still a slider.
            return GameSettingControl.Slider;
        }

        if (type is "list" or "radio" or "radio_h" or "radio_v"
            || type.Contains("radio", StringComparison.Ordinal))
        {
            // Dynamic game-backed lists cannot be evaluated outside the game.
            // Preserve their preset semantics instead of permitting arbitrary text.
            return GameSettingControl.Select;
        }

        return type == "input"
            ? GameSettingControl.Text
            : null;
    }

    private static IReadOnlyList<GameSettingChoice>? ResolveChoices(AnomalyConfigurationEntry entry)
    {
        // Values remain in axr_options after their mod is disabled. Preserve
        // these known controls without loading inactive scripts over the profile.
        if (entry.Kind == AnomalyConfigurationKind.Mcm && string.IsNullOrWhiteSpace(entry.ControlType))
        {
            var authored = MapChoices(entry.Choices);
            if (authored is not null) return authored;
            return entry.Key.ToLowerInvariant() switch
            {
                "bas_lasers/keybind" => DikKeyChoices,
                "bas_lasers/modifier" => BasLaserPressModes,
                "bas_lasers/second_key" => BasLaserModifierKeys,
                _ => null,
            };
        }

        return entry.ControlType?.ToLowerInvariant() switch
        {
            "key_bind" or "keybind" => DikKeyChoices,
            "game_keybind" => entry.Choices is null || ReferenceEquals(entry.Choices, AnomalyKeyBindings.GameKeyChoices)
                ? GameKeyChoices
                : MapChoices(entry.Choices),
            _ => MapChoices(entry.Choices),
        };
    }

    public static string NumericValue(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number)
            ? number.ToString("G", CultureInfo.InvariantCulture)
            : string.Empty;

    public static string ChoiceLabel(string value) => value.Trim().ToLowerInvariant() switch
    {
        "st_opt_off" or "off" or "false" => "Выключено",
        "st_opt_on" or "on" or "true" => "Включено",
        "st_opt_low" => "Низкое",
        "st_opt_medium" => "Среднее",
        "st_opt_high" => "Высокое",
        "st_opt_ultra" => "Максимальное",
        "st_opt_extreme" => "Экстремальное",
        "none" or "" => "Не назначено",
        _ => value,
    };

    private static GameSettingChoice[]? MapChoices(
        IReadOnlyList<AnomalyConfigurationChoice>? choices) =>
        choices is { Count: > 0 }
            ? choices.Select(choice => new GameSettingChoice(choice.Value, choice.Label)).ToArray()
            : null;

    public static string CategoryTitle(AnomalyConfigurationKind kind, string category) =>
        kind == AnomalyConfigurationKind.Mcm && McmModules.TryGetValue(category, out var title)
            ? title
            : kind == AnomalyConfigurationKind.Mcm ? Humanize(category) : category;

    private static GameSettingControl InferControl(AnomalyConfigurationEntry entry)
    {
        if (entry.IsBoolean)
        {
            return GameSettingControl.Toggle;
        }

        return double.TryParse(entry.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? GameSettingControl.Number
            : GameSettingControl.Text;
    }

    private static double InferStep(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return 1;
        }

        return value.Contains('.') ? Math.Abs(number) < 1 ? 0.01 : 0.1 : 1;
    }

    public static string Humanize(string value)
    {
        var text = CamelCaseBoundary().Replace(value.Replace('_', ' ').Replace('-', ' '), "$1 $2");
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => Words.TryGetValue(part, out var translated) ? translated : part)
            .ToArray();
        if (parts.Length == 0)
        {
            return value;
        }

        var result = string.Join(' ', parts);
        return char.ToUpperInvariant(result[0]) + result[1..];
    }

    private static GameSettingView Toggle(string title, string description, string category) =>
        new(title, description, category, GameSettingControl.Toggle, true);

    private static GameSettingView Slider(string title, string description, string category, double min, double max, double step) =>
        new(title, description, category, GameSettingControl.Slider, true, min, max, step);

    private static GameSettingView Select(string title, string description, string category, IReadOnlyList<GameSettingChoice> choices) =>
        new(title, description, category, GameSettingControl.Select, true, Choices: choices);

    private static GameSettingView Text(string title, string description, string category) =>
        new(title, description, category, GameSettingControl.Text, true);

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex CamelCaseBoundary();
}
