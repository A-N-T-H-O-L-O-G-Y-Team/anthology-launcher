using System.Text.Json;
using System.Text.RegularExpressions;

namespace Anthology.Launcher;

public sealed class LauncherDesign
{
    public DesignLayout Detailed { get; set; } = new();
    public DesignLayout Compact { get; set; } = new();
    public List<DesignPreset> Presets { get; set; } = [];
    public LauncherDesign Copy() => JsonSerializer.Deserialize<LauncherDesign>(JsonSerializer.Serialize(this))!;
    public void Normalize()
    {
        Detailed ??= new(); Compact ??= new(); Presets ??= [];
        Detailed.Normalize(); Compact.Normalize();
        Presets = Presets.Where(p => p is not null).Take(10).ToList();
        foreach (var preset in Presets)
        {
            preset.Name = (preset.Name ?? "Стиль").Trim();
            if (preset.Name.Length > 48) preset.Name = preset.Name[..48];
            preset.Detailed ??= new(); preset.Compact ??= new();
            preset.Detailed.Normalize(); preset.Compact.Normalize();
        }
    }
}
public sealed class DesignPreset
{
    public string Name { get; set; } = "Стиль";
    public DesignLayout Detailed { get; set; } = new();
    public DesignLayout Compact { get; set; } = new();
}
public sealed class DesignLayout
{
    public string? Background { get; set; }
    public string? Foreground { get; set; }
    public string? Accent { get; set; }
    public Dictionary<string, DesignElement> Elements { get; set; } = [];
    public DesignLayout Copy() => JsonSerializer.Deserialize<DesignLayout>(JsonSerializer.Serialize(this))!;
    public void Normalize()
    {
        Background = DesignElement.Color(Background); Foreground = DesignElement.Color(Foreground); Accent = DesignElement.Color(Accent);
        Elements = (Elements ?? []).Where(p => Regex.IsMatch(p.Key, @"^[a-zA-Z0-9_.:/-]{1,240}$"))
            .Take(600).ToDictionary(p => p.Key, p => p.Value ?? new DesignElement());
        foreach (var element in Elements.Values) element.Normalize();
    }
}
public sealed class DesignElement
{
    public string? Background { get; set; }
    public string? Foreground { get; set; }
    public string? BorderColor { get; set; }
    public int? Order { get; set; }
    public int? Radius { get; set; }
    public int? Padding { get; set; }
    public int? FontSize { get; set; }
    public int? Width { get; set; }
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public int DividerBefore { get; set; }
    public int DividerAfter { get; set; }
    public bool Underline { get; set; }
    public bool Bold { get; set; }
    public void Normalize()
    {
        Background = Color(Background); Foreground = Color(Foreground); BorderColor = Color(BorderColor);
        Order = Clamp(Order,-100,100); Radius = Clamp(Radius,0,50); Padding = Clamp(Padding,0,60);
        FontSize = Clamp(FontSize,8,48); Width = Clamp(Width,10,100);
        OffsetX = Math.Clamp(OffsetX,-200,200); OffsetY = Math.Clamp(OffsetY,-200,200);
        DividerBefore = Math.Clamp(DividerBefore,0,12); DividerAfter = Math.Clamp(DividerAfter,0,12);
    }
    private static int? Clamp(int? value,int min,int max) => value is null ? null : Math.Clamp(value.Value,min,max);
    public static string? Color(string? value) => value is not null && Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$") ? value : null;
}
