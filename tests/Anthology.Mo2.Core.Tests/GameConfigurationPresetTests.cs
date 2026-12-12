using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class GameConfigurationPresetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "anthology-presets-" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");
    private string UserFile => Path.Combine(Game, "appdata", "user.ltx");
    private string AxrFile => Path.Combine(Game, "gamedata", "configs", "axr_options.ltx");
    private string Library => Path.Combine(_root, "player-presets");
    private GameConfigurationPresetStore Store => new(Library);
    private string Mo2 => Path.Combine(_root, "mo2");
    private string OverwriteAxr => Path.Combine(Mo2, "overwrite", "gamedata", "configs", "axr_options.ltx");
    private GameConfigurationPresetStore Modded(string profile = "HARD") => new(Library, Mo2, profile);

    [Fact]
    public void CompatibleApplyUsesCurrentPlayerFilesAndExactUndoRestoresBoth()
    {
        WriteGame("vid_mode 3840x2160\nr2_sun_shafts high\n"u8.ToArray(), "[options]\nquality = 1\n"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "");
        WriteMo2("overwrite/gamedata/configs/axr_options.ltx", "[options]\nquality = 3\nmissing_mod = true\n");
        var preset=Modded().Create("portable",Game);
        var user="vid_mode 1920x1080\r\nr2_sun_shafts low\r\n"u8.ToArray();
        var axr="[options]\r\nquality = 1\r\nplayer_only = 7\r\n"u8.ToArray();
        File.WriteAllBytes(UserFile,user);File.WriteAllBytes(OverwriteAxr,axr);
        Modded().ApplyCompatible(preset.Id,Game);
        Assert.Equal("vid_mode 1920x1080\r\nr2_sun_shafts high\r\n",File.ReadAllText(UserFile));
        Assert.Equal("[options]\r\nquality = 3\r\nplayer_only = 7\r\n",File.ReadAllText(OverwriteAxr));
        Modded().RestoreBackup(Game);
        Assert.Equal(user,File.ReadAllBytes(UserFile));Assert.Equal(axr,File.ReadAllBytes(OverwriteAxr));
    }

    [Fact]
    public void BundledPresetsImportAllFourWithoutGameOrActivationAndOnlyOnce()
    {
        Assert.False(Directory.Exists(Game));
        Assert.Equal(4, Store.ImportBundledPresets());
        var presets = Store.List();
        Assert.Equal(4, presets.Count);
        Assert.Contains(presets, p => p.Name.Contains("ReVo_Online"));
        Assert.Contains(presets, p => p.Name.Contains("Nick_Riddman"));
        Assert.Contains(presets, p => p.Name.Contains("Шура"));
        Assert.Contains(presets, p => p.Name.Contains("Hydra Dominatus"));
        Assert.Equal(0, Store.ImportBundledPresets());
        Assert.Null(Store.SelectedId(Game));
        Assert.Empty(Store.ActiveCommands(Game));
        Assert.Empty(Store.ActiveSessionCommands(Game));
        Assert.False(Directory.Exists(Game));
        foreach (var path in Directory.GetFiles(Library, "*.json"))
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal("", json.RootElement.GetProperty("GameKey").GetString());
        }
    }

    [Fact]
    public void BundledPresetsKeepPlayerEditsAndDoNotResurrectDeletedSnapshots()
    {
        Store.ImportBundledPresets();
        var first = Store.List()[0];
        Store.Rename(first.Id, "Мои изменения");
        Store.SaveCommands(first.Id, "r2_sun off");
        var edited = File.ReadAllBytes(Path.Combine(Library, first.Id + ".json"));
        var removed = Store.List().First(p => p.Id != first.Id);
        var trash = Store.Delete(removed.Id);
        Assert.Equal(0, Store.ImportBundledPresets());
        Assert.Equal(edited, File.ReadAllBytes(Path.Combine(Library, first.Id + ".json")));
        Assert.DoesNotContain(Store.List(), p => p.Id == removed.Id);
        Assert.True(File.Exists(trash));
    }

    [Fact]
    public void BundledFirstImportDoesNotReplaceAnExistingSameIdOrUnrelatedPlayerPreset()
    {
        Store.ImportBundledPresets();
        var first = Store.List()[0];
        Store.Rename(first.Id, "Existing before update");
        File.Delete(Path.Combine(Library, "BundledImports", first.Id + ".json"));
        WriteGame("player-user"u8.ToArray(), "player-axr"u8.ToArray());
        var personal = Store.Create("My own preset", Game, "r2_sun off");
        var before = File.ReadAllBytes(Path.Combine(Library, first.Id + ".json"));
        Assert.Equal(0, Store.ImportBundledPresets());
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Library, first.Id + ".json")));
        Assert.Contains(Store.List(), p => p.Id == personal.Id);
        Assert.Equal(personal.Id, Store.SelectedId(Game));
        Assert.Equal("player-user", File.ReadAllText(UserFile));
        Assert.Equal("player-axr", File.ReadAllText(AxrFile));
    }

    [Fact]
    public void EveryBundledPresetAppliesItsSavedBytesToMo2OverwriteAndCanUndo()
    {
        WriteGame("player-user"u8.ToArray(), "base-axr"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "");
        WriteMo2("overwrite/gamedata/configs/axr_options.ltx", "player-axr");
        Modded().ImportBundledPresets();
        foreach (var preset in Modded().List())
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Library, preset.Id + ".json")));
            Modded().Apply(preset.Id, Game);
            Assert.Equal(Convert.FromBase64String(json.RootElement.GetProperty("UserLtx").GetString()!), File.ReadAllBytes(UserFile));
            Assert.Equal(Convert.FromBase64String(json.RootElement.GetProperty("AxrOptions").GetString()!), File.ReadAllBytes(OverwriteAxr));
            Assert.Equal(preset.ConsoleCommands, Modded().ActiveCommands(Game));
            Assert.Equal(preset.SessionConsoleCommands, Modded().ActiveSessionCommands(Game));
            Assert.Equal("base-axr", File.ReadAllText(AxrFile));
            Modded().RestoreBackup(Game);
            Assert.Equal("player-user", File.ReadAllText(UserFile));
            Assert.Equal("player-axr", File.ReadAllText(OverwriteAxr));
        }
    }

    private void WriteMo2(string relative, string text)
    {
        var target = Path.Combine(Mo2, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, text);
    }

    [Fact]
    public void OverwriteWinsAndCaptureApplyUndoNeverChangeBaseOrModDefaults()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "+high\n+low\n-disabled\n");
        WriteMo2("mods/high/gamedata/configs/axr_options.ltx", "high");
        WriteMo2("mods/low/gamedata/configs/axr_options.ltx", "low");
        WriteMo2("mods/disabled/gamedata/configs/axr_options.ltx", "disabled");
        WriteMo2("overwrite/gamedata/configs/axr_options.ltx", "player-settings");
        var preset = Modded().Create("modpack", Game);
        File.WriteAllText(OverwriteAxr, "changed");
        Modded().Apply(preset.Id, Game);
        Assert.Equal("player-settings", File.ReadAllText(OverwriteAxr));
        Modded().RestoreBackup(Game);
        Assert.Equal("changed", File.ReadAllText(OverwriteAxr));
        Assert.Equal("base", File.ReadAllText(AxrFile));
        Assert.Equal("high", File.ReadAllText(Path.Combine(Mo2, "mods/high/gamedata/configs/axr_options.ltx")));
    }

    [Fact]
    public void MissingOverwriteUsesWinningEnabledModAndUndoRemovesOnlyCreatedOverride()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "+high\n+low\n-disabled\n");
        WriteMo2("mods/high/gamedata/configs/axr_options.ltx", "high");
        WriteMo2("mods/low/gamedata/configs/axr_options.ltx", "low");
        WriteMo2("mods/disabled/gamedata/configs/axr_options.ltx", "disabled");
        var preset = Modded().Create("winning", Game);
        Assert.False(File.Exists(OverwriteAxr));
        Modded().Apply(preset.Id, Game);
        Assert.Equal("high", File.ReadAllText(OverwriteAxr));
        Modded().RestoreBackup(Game);
        Assert.False(File.Exists(OverwriteAxr));
        Assert.Equal("base", File.ReadAllText(AxrFile));
        Assert.Equal("high", File.ReadAllText(GameConfigurationFiles.Resolve(Game, Mo2, "HARD").AxrSource!));
    }

    [Fact]
    public void ModpackWorksWithoutBaseAxrAndCapturesGameWritesInOverwrite()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        File.Delete(AxrFile);
        WriteMo2("profiles/HARD/modlist.txt", "");
        WriteMo2("overwrite/gamedata/configs/axr_options.ltx", "before-game");
        var preset = Modded().Create("player", Game);
        File.WriteAllText(OverwriteAxr, "after-game");
        Assert.True(Modded().CaptureGameChanges(Game));
        Assert.False(Modded().CaptureGameChanges(Game));
        File.WriteAllText(OverwriteAxr, "changed-again");
        Modded().Apply(preset.Id, Game);
        Assert.Equal("after-game", File.ReadAllText(OverwriteAxr));
        Assert.False(File.Exists(AxrFile));
    }

    [Fact]
    public void OriginalAndMo2ProfilesHaveSeparateSelectionsCommandsAndUndo()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "");
        WriteMo2("profiles/Standard/modlist.txt", "");
        var original = Store.Create("original", Game, "r2_sun off");
        Store.Apply(original.Id, Game);
        var modded = Modded().Create("modpack", Game, "r2_sun on");
        Modded().Apply(modded.Id, Game);
        Assert.Equal(original.Id, Store.SelectedId(Game));
        Assert.Equal(modded.Id, Modded().SelectedId(Game));
        Assert.Null(Modded("Standard").SelectedId(Game));
        Assert.False(Modded("Standard").HasBackup(Game));
        Assert.Equal("r2_sun off", Store.ActiveCommands(Game));
        Assert.Equal("r2_sun on", Modded().ActiveCommands(Game));
        Assert.Empty(Modded("Standard").ActiveCommands(Game));
    }

    [Fact]
    public void ExplicitProfileBeatsIniSelectionAndCustomOverwriteDirectoryIsUsed()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        WriteMo2("ModOrganizer.ini", "[General]\nselected_profile=Other\n[Settings]\noverwrite_directory=%BASE_DIR%/player-output\n");
        WriteMo2("profiles/HARD/modlist.txt", "+wanted\n");
        WriteMo2("profiles/Other/modlist.txt", "+other\n");
        WriteMo2("mods/wanted/gamedata/configs/axr_options.ltx", "wanted");
        WriteMo2("mods/other/gamedata/configs/axr_options.ltx", "other");
        var preset = Modded().Create("explicit", Game);
        Modded().Apply(preset.Id, Game);
        Assert.Equal("wanted", File.ReadAllText(Path.Combine(Mo2, "player-output/gamedata/configs/axr_options.ltx")));
        Assert.False(File.Exists(OverwriteAxr));
    }

    [Fact]
    public void ActivationFailureRollsBackNewOverrideAndBothConfigFiles()
    {
        WriteGame("user"u8.ToArray(), "base"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "");
        var preset = Modded().Create("snapshot", Game);
        var selected = Assert.Single(Directory.GetFiles(Path.Combine(Library, "Selected")));
        File.WriteAllText(UserFile, "before-failure");
        File.SetAttributes(selected, FileAttributes.ReadOnly);
        try { Assert.Throws<IOException>(() => Modded().Apply(preset.Id, Game)); }
        finally { File.SetAttributes(selected, FileAttributes.Normal); }
        Assert.False(File.Exists(OverwriteAxr));
        Assert.Equal("before-failure", File.ReadAllText(UserFile));
        Assert.Equal("base", File.ReadAllText(AxrFile));
        Assert.Empty(Modded().ActiveCommands(Game));
    }

    [Fact]
    public void Mo2UserOverlayIsCapturedAndModOwnedUserIsNotOverwritten()
    {
        WriteGame("base-user"u8.ToArray(), "base-axr"u8.ToArray());
        WriteMo2("profiles/HARD/modlist.txt", "+config\n");
        WriteMo2("mods/config/appdata/user.ltx", "mod-user");
        var preset = Modded().Create("overlay", Game, "r2_sun on");
        Modded().Apply(preset.Id, Game);
        var overlay = Path.Combine(Mo2, "overwrite/appdata/user.ltx");
        Assert.Equal("mod-user", File.ReadAllText(overlay));
        Modded().PrepareLaunch(Game);
        Assert.Contains(GameStartupCommands.Hook, File.ReadAllText(overlay));
        Assert.Equal("base-user", File.ReadAllText(UserFile));
        Assert.Equal("mod-user", File.ReadAllText(Path.Combine(Mo2, "mods/config/appdata/user.ltx")));
    }

    [Fact]
    public void ApplyAndUndoPreserveBothFilesByteForByteIncludingLegacyEncoding()
    {
        byte[] user = [0xff, 0xfe, 0x61, 0x00, 0x0d, 0x00, 0x0a, 0x00];
        byte[] axr = [0x5b, 0x6d, 0x63, 0x6d, 0x5d, 0x0d, 0x0a, 0xef, 0xf0, 0xe8, 0xe2];
        WriteGame(user, axr);
        var saved = Store.Create("Мой MCM + графика", Game);
        File.WriteAllText(UserFile, "changed-user");
        File.WriteAllText(AxrFile, "changed-axr");
        var backup = Store.Apply(saved.Id, Game);
        Assert.Equal(user, File.ReadAllBytes(UserFile));
        Assert.Equal(axr, File.ReadAllBytes(AxrFile));
        Assert.True(File.Exists(backup));
        Assert.True(Store.HasBackup(Game));
        Store.RestoreBackup(Game);
        Assert.Equal("changed-user", File.ReadAllText(UserFile));
        Assert.Equal("changed-axr", File.ReadAllText(AxrFile));
    }

    [Fact]
    public void ReplaceRenameAndDeleteNeverTouchGameAndKeepOldPresetRecoverable()
    {
        WriteGame("old-user"u8.ToArray(), "old-axr"u8.ToArray());
        var preset = Store.Create("one", Game);
        Store.Rename(preset.Id, "renamed");
        File.WriteAllText(UserFile, "new-user");
        Store.Replace(preset.Id, Game);
        Assert.Equal("renamed", Assert.Single(Store.List()).Name);
        Assert.Single(Directory.GetFiles(Path.Combine(Library, "Trash")));
        var trash = Store.Delete(preset.Id);
        Assert.Empty(Store.List());
        Assert.True(File.Exists(trash));
        Assert.Equal("new-user", File.ReadAllText(UserFile));
        Assert.Equal("old-axr", File.ReadAllText(AxrFile));
    }

    [Fact]
    public void SecondFileFailureRollsBackTheFirstAndPreservesBackup()
    {
        WriteGame("preset-user"u8.ToArray(), "preset-axr"u8.ToArray());
        var preset = Store.Create("read only", Game);
        File.WriteAllText(UserFile, "original-user");
        File.WriteAllText(AxrFile, "original-axr");
        File.SetAttributes(AxrFile, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<IOException>(() => Store.Apply(preset.Id, Game));
            Assert.Equal("original-user", File.ReadAllText(UserFile));
            Assert.Equal("original-axr", File.ReadAllText(AxrFile));
            Assert.True(Store.HasBackup(Game));
        }
        finally { File.SetAttributes(AxrFile, FileAttributes.Normal); }
        Assert.Empty(Directory.GetFiles(Game, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("C:\\outside")]
    [InlineData("")]
    public void UntrustedIdCannotEscapePresetLibrary(string id)
    {
        WriteGame("u"u8.ToArray(), "a"u8.ToArray());
        Assert.Throws<ArgumentException>(() => Store.Apply(id, Game));
        Assert.Throws<ArgumentException>(() => Store.Delete(id));
        Assert.Equal("u", File.ReadAllText(UserFile));
    }

    [Fact]
    public void CorruptPresetIsRejectedBeforeChangingEitherConfig()
    {
        WriteGame("user-original"u8.ToArray(), "axr-original"u8.ToArray());
        var preset = Store.Create("corrupt", Game);
        var path = Path.Combine(Library, preset.Id + ".json");
        var json = File.ReadAllText(path).Replace(Convert.ToBase64String("user-original"u8), Convert.ToBase64String("user-modified"u8), StringComparison.Ordinal);
        File.WriteAllText(path, json);
        Assert.Throws<InvalidDataException>(() => Store.Apply(preset.Id, Game));
        Assert.Equal("user-original", File.ReadAllText(UserFile));
        Assert.Equal("axr-original", File.ReadAllText(AxrFile));
        Assert.False(Store.HasBackup(Game));
    }

    [Fact]
    public void UsesConfiguredAppDataAndKeepsBackupsSeparateForDifferentGames()
    {
        WriteGame("default-user"u8.ToArray(), "axr"u8.ToArray());
        var data = Path.Combine(_root, "external-appdata");
        Directory.CreateDirectory(data);
        var configuredUser = Path.Combine(data, "user.ltx");
        File.WriteAllText(configuredUser, "configured-user");
        File.WriteAllText(Path.Combine(Game, "fsgame.ltx"), "$app_data_root$ = true| false| " + data.Replace('\\', '/') + "/\n");
        var preset = Store.Create("configured", Game);
        File.WriteAllText(configuredUser, "changed-configured-user");
        Store.Apply(preset.Id, Game);
        Assert.Equal("configured-user", File.ReadAllText(configuredUser));
        Assert.Equal("default-user", File.ReadAllText(UserFile));
        var otherGame = Path.Combine(_root, "different-game");
        Assert.False(Store.HasBackup(otherGame));
        Assert.Throws<FileNotFoundException>(() => Store.RestoreBackup(otherGame));
    }

    [Fact]
    public void MissingConfigCannotCreateAnIncompletePreset()
    {
        Directory.CreateDirectory(Game);
        Assert.Throws<FileNotFoundException>(() => Store.Create("missing", Game));
        Assert.Empty(Store.List());
    }

    private void WriteGame(byte[] user, byte[] axr)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(UserFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(AxrFile)!);
        File.WriteAllBytes(UserFile, user);
        File.WriteAllBytes(AxrFile, axr);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
