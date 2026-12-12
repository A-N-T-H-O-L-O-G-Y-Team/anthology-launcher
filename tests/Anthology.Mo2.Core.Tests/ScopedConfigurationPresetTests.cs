using System.Text;
using System.Text.Json.Nodes;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class ScopedConfigurationPresetTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "anthology-scoped-" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(root, "game");
    private string Library => Path.Combine(root, "presets");
    private string Mo2 => Path.Combine(root, "mo2");
    private string User => Path.Combine(Game, "appdata/user.ltx");
    private string Axr => Path.Combine(Game, "gamedata/configs/axr_options.ltx");
    private GameConfigurationPresetStore Store => new(Library);
    private static readonly string[] VideoSss = ["anomaly/video", "mcm/sss"];

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }
    private void Initialize()
    {
        Write(User, "vid_mode 3840x2160\nr2_sun_quality st_opt_high\nmouse_sens 0.1\nbind jump kSPACE\ng_god on\n");
        Write(Axr, "[options]\nvideo/general/quality = 3\ngameplay/general/difficulty = 2\n[mcm]\nsss/rain/quality = high\nother_mod/feature = true\n");
    }

    [Fact]
    public void SavesOnlySelectedValuesAndMergesIntoCurrentFilesWithExactUndo()
    {
        Initialize();
        var p = Store.CreateSections("Видео + SSS", Game, VideoSss);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Library, p.Id + ".json")))!;
        Assert.Equal(2, json["Schema"]!.GetValue<int>());
        Assert.Equal("", json["UserLtx"]!.GetValue<string>());
        Assert.Equal("", json["AxrOptions"]!.GetValue<string>());
        var saved = json["Values"]!.ToJsonString();
        Assert.DoesNotContain("mouse_sens", saved);
        Assert.DoesNotContain("other_mod", saved);
        Assert.DoesNotContain("vid_mode", saved);
        const string user = "vid_mode 1920x1080\r\nr2_sun_quality st_opt_low ; мои тени\r\nmouse_sens 0.9\r\nbind jump kJ\r\ng_god off\r\n";
        const string axr = "[options]\r\nvideo/general/quality = 1 ; own comment\r\ngameplay/general/difficulty = 5\r\n[mcm]\r\nsss/rain/quality = low\r\nother_mod/feature = false\r\nnew_mod/value = 42\r\n";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp = Encoding.GetEncoding(1251);
        File.WriteAllBytes(User, cp.GetBytes(user));
        var bom = new UTF8Encoding(true);
        File.WriteAllBytes(Axr, bom.GetPreamble().Concat(bom.GetBytes(axr)).ToArray());
        var beforeUser = File.ReadAllBytes(User);
        var beforeAxr = File.ReadAllBytes(Axr);
        Store.ApplySections(p.Id, Game, VideoSss);
        Assert.Equal(cp.GetBytes(user.Replace("st_opt_low", "st_opt_high")), File.ReadAllBytes(User));
        Assert.Equal(bom.GetPreamble().Concat(bom.GetBytes(axr.Replace("quality = 1", "quality = 3").Replace("quality = low", "quality = high"))).ToArray(), File.ReadAllBytes(Axr));
        Store.RestoreBackup(Game);
        Assert.Equal(beforeUser, File.ReadAllBytes(User));
        Assert.Equal(beforeAxr, File.ReadAllBytes(Axr));
    }

    [Fact]
    public void UsesOverwriteWithoutTouchingUserOrAddonDefaultsAndFiltersProfiles()
    {
        Initialize();
        Write(Path.Combine(Mo2, "profiles/HARD/modlist.txt"), "+sss\n");
        Write(Path.Combine(Mo2, "profiles/EASY/modlist.txt"), "+sss\n");
        var addon = Path.Combine(Mo2, "mods/sss/gamedata/configs/axr_options.ltx");
        var overwrite = Path.Combine(Mo2, "overwrite/gamedata/configs/axr_options.ltx");
        Write(addon, "[mcm]\nsss/rain/quality = medium\n");
        Write(overwrite, "[mcm]\nsss/rain/quality = ultra\nother_mod/feature = false\n");
        var hard = new GameConfigurationPresetStore(Library, Mo2, "HARD");
        var easy = new GameConfigurationPresetStore(Library, Mo2, "EASY");
        var preset = hard.CreateSections("SSS only", Game, ["mcm/sss"]);
        var timestamp = File.GetLastWriteTimeUtc(User);
        var user = File.ReadAllBytes(User);
        var axr = File.ReadAllBytes(Axr);
        Write(overwrite, "[mcm]\nsss/rain/quality = low\nother_mod/feature = true\n");
        hard.ApplySections(preset.Id, Game, ["mcm/sss"]);
        Assert.Equal("[mcm]\nsss/rain/quality = ultra\nother_mod/feature = true\n", File.ReadAllText(overwrite));
        Assert.Equal(user, File.ReadAllBytes(User));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(User));
        Assert.Equal(axr, File.ReadAllBytes(Axr));
        Assert.Contains("medium", File.ReadAllText(addon));
        Assert.Single(hard.List(Game));
        Assert.Empty(easy.List(Game));
        Assert.Throws<InvalidOperationException>(() => easy.ApplySections(preset.Id, Game, ["mcm/sss"]));
    }

    [Fact]
    public void ApplyingSubsetCreatesItsOwnActiveScopeAndAutoCaptureIgnoresOtherChanges()
    {
        Initialize();
        var p = Store.CreateSections("both", Game, VideoSss);
        Store.ApplySections(p.Id, Game, ["mcm/sss"]);
        var active = Store.SelectedId(Game);
        Assert.NotEqual(p.Id, active);
        Write(User, "r2_sun_quality st_opt_low\nmouse_sens 0.5\n");
        Assert.False(Store.CaptureGameChanges(Game));
        Write(Axr, "[mcm]\nsss/rain/quality = low\nother_mod/feature = false\n");
        Assert.True(Store.CaptureGameChanges(Game));
        Assert.Equal(new[] { "mcm/sss" }, Store.List(Game).Single(x => x.Id == active).Sections);
        Assert.Equal(VideoSss, Store.List(Game).Single(x => x.Id == p.Id).Sections);
    }

    [Fact]
    public void MissingKeysAndMislabelledKeysCannotOverwriteAnotherSection()
    {
        Initialize();
        var p = Store.CreateSections("video", Game, ["anomaly/video"]);
        var path = Path.Combine(Library, p.Id + ".json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["Values"]!.AsArray().Add(new JsonObject { ["SectionId"] = "anomaly/video", ["UserLtx"] = true, ["Key"] = "mouse_sens", ["Value"] = "99" });
        File.WriteAllText(path, json.ToJsonString());
        Write(User, "vid_mode 1920x1080\nmouse_sens 0.7\n");
        Store.ApplySections(p.Id, Game, ["anomaly/video"]);
        Assert.Equal("vid_mode 1920x1080\nmouse_sens 0.7\n", File.ReadAllText(User));
    }

    [Fact]
    public void LegacyPresetIsConvertedToOwnedValuesWithoutChangingOriginal()
    {
        Initialize();
        var p = Store.Create("legacy", Game);
        var original = File.ReadAllBytes(Path.Combine(Library, p.Id + ".json"));
        Write(User, "r2_sun_quality st_opt_low\nmouse_sens 0.9\n");
        Store.ApplySections(p.Id, Game, ["anomaly/video"]);
        Assert.NotEqual(p.Id, Store.SelectedId(Game));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(Library, p.Id + ".json")));
        Assert.Equal("r2_sun_quality st_opt_high\nmouse_sens 0.9\n", File.ReadAllText(User));
    }

    [Fact]
    public void ScopedApplyDoesNotDisableActiveCommands()
    {
        Initialize();
        var commands = Store.CreateSections("commands", Game, [ConfigurationPresetSections.Commands], "r2_sun on");
        Store.ApplySections(commands.Id, Game, [ConfigurationPresetSections.Commands]);
        var p = Store.CreateSections("video", Game, ["anomaly/video"]);
        Store.ApplySections(p.Id, Game, ["anomaly/video"]);
        Assert.Equal("r2_sun on", Store.ActiveCommands(Game));
    }

    [Fact]
    public void RequiresExistingGeneratedFilesAndNonEmptySelection()
    {
        Initialize();
        Assert.Throws<ArgumentException>(() => Store.CreateSections("none", Game, []));
        File.Delete(Axr);
        Assert.Throws<FileNotFoundException>(() => Store.CreateSections("video", Game, ["anomaly/video"]));
        Assert.False(File.Exists(Axr));
    }

    [Fact]
    public void LauncherDoesNotAutoCaptureAnUnconvertedLegacySnapshot()
    {
        Initialize();
        var p = Store.Create("legacy", Game);
        var path = Path.Combine(Library, p.Id + ".json");
        var before = File.ReadAllBytes(path);
        Write(User, "r2_sun_quality st_opt_low\n");
        Assert.False(Store.CaptureGameChanges(Game, scopedOnly: true));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void TamperedNullPayloadIsRejectedBeforeTouchingGame()
    {
        Initialize();
        var p = Store.CreateSections("video", Game, ["anomaly/video"]);
        var path = Path.Combine(Library, p.Id + ".json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["UserLtx"] = null;
        File.WriteAllText(path, json.ToJsonString());
        var before = File.ReadAllBytes(User);
        Assert.Throws<InvalidDataException>(() => Store.ApplySections(p.Id, Game, ["anomaly/video"]));
        Assert.Equal(before, File.ReadAllBytes(User));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
