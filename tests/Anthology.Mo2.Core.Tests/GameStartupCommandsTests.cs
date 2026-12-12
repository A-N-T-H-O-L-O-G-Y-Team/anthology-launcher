using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class GameStartupCommandsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "anthology-commands-" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");
    private string User => Path.Combine(Game, "appdata", "user.ltx");
    private string Script => Path.Combine(Game, "appdata", GameStartupCommands.ScriptName);
    private string Backup => Path.Combine(_root, "backup", "user.ltx");
    private string Library => Path.Combine(_root, "library");
    private GameConfigurationPresetStore Store => new(Library);

    public GameStartupCommandsTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(User)!);
        Directory.CreateDirectory(Path.Combine(Game, "gamedata", "configs"));
        File.WriteAllBytes(User, "r2_sun off\r\n"u8.ToArray());
        File.WriteAllText(Path.Combine(Game, "gamedata", "configs", "axr_options.ltx"), "[mcm]\nfoo = false");
    }

    [Fact]
    public void CommandsAreSavedPerPresetAndOnlyActivatedByApplyWithUndo()
    {
        var preset = Store.Create("one", Game, "r2_sun on\r\nr2_sun_quality st_opt_high");
        Assert.Empty(Store.ActiveCommands(Game));
        Assert.Equal("r2_sun on\nr2_sun_quality st_opt_high", preset.ConsoleCommands);
        Store.Apply(preset.Id, Game);
        Assert.Equal(preset.ConsoleCommands, Store.ActiveCommands(Game));
        Store.SaveCommands(preset.Id, "r2_sun off");
        Assert.Equal(preset.ConsoleCommands, Store.ActiveCommands(Game));
        Store.Replace(preset.Id, Game);
        Assert.Equal("r2_sun off", Assert.Single(Store.List()).ConsoleCommands);
        Store.Rename(preset.Id, "renamed");
        Assert.Equal("r2_sun off", Assert.Single(Store.List()).ConsoleCommands);
        Store.RestoreBackup(Game);
        Assert.Empty(Store.ActiveCommands(Game));
        Store.Apply(preset.Id, Game);
        var next = Store.Create("captures active", Game);
        Assert.Equal("r2_sun off", next.ConsoleCommands);
        Store.SaveCommands(next.Id, "");
        Store.Apply(next.Id, Game);
        Assert.Empty(Store.ActiveCommands(Game));
    }

    [Theory]
    [InlineData("r2_sun off")]
    [InlineData("r2_sun off\r\n")]
    [InlineData("r2_sun off\n")]
    public void LaunchIsIdempotentAndDisableRestoresExactOriginalBytes(string content)
    {
        var original = Encoding.UTF8.GetBytes(content + " // Русский");
        File.WriteAllBytes(User, original);
        GameStartupCommands.Prepare(Game, "r2_sun on\nr2_sun_quality st_opt_high", Backup);
        Assert.Equal(original, File.ReadAllBytes(Backup));
        var prepared = File.ReadAllBytes(User);
        Assert.Equal(1, File.ReadAllText(User).Split(GameStartupCommands.Hook).Length - 1);
        Assert.Equal("r2_sun on\r\nr2_sun_quality st_opt_high\r\n", File.ReadAllText(Script));
        Assert.Equal(original, GameStartupCommands.WithoutHook(prepared));
        GameStartupCommands.Prepare(Game, "r2_sun on\nr2_sun_quality st_opt_high", Backup);
        Assert.Equal(prepared, File.ReadAllBytes(User));
        GameStartupCommands.Prepare(Game, "", Backup);
        Assert.Equal(original, File.ReadAllBytes(User));
        Assert.Empty(File.ReadAllBytes(Script));
    }

    [Fact]
    public void LegacyConfigBytesAndConsoleCyrillicAreNotReencoded()
    {
        byte[] original = [0x3b, 0xef, 0xf0, 0xe8, 0xe2, 0x0d, 0x0a];
        File.WriteAllBytes(User, original);
        GameStartupCommands.Prepare(Game, "g_player_name Шура", Backup);
        Assert.True(File.ReadAllBytes(User).AsSpan().StartsWith(original));
        Assert.Equal(new byte[] { 0xd8, 0xf3, 0xf0, 0xe0 }, File.ReadAllBytes(Script)[14..18]);
        GameStartupCommands.Prepare(Game, "", Backup);
        Assert.Equal(original, File.ReadAllBytes(User));
    }

    [Fact]
    public void HookIsReinstalledAfterEngineCfgSaveAndNeverCapturedInPresets()
    {
        var preset = Store.Create("commands", Game, "r2_sun on");
        Store.Apply(preset.Id, Game);
        Store.PrepareLaunch(Game);
        var snapshot = Store.Create("snapshot", Game);
        Store.Apply(snapshot.Id, Game);
        Assert.DoesNotContain(GameStartupCommands.Hook, File.ReadAllText(User));
        Store.PrepareLaunch(Game);
        File.WriteAllText(User, "r2_sun on\n"); // engine cfg_save rewrites registered settings only
        Store.PrepareLaunch(Game);
        Assert.Equal(1, File.ReadAllText(User).Split(GameStartupCommands.Hook).Length - 1);
    }

    [Fact]
    public void ReadOnlyUserRollsBackChangedScriptAndPresetActivationFailureRollsBackConfigs()
    {
        GameStartupCommands.Prepare(Game, "r2_sun on", Backup);
        var oldScript = File.ReadAllBytes(Script);
        File.WriteAllText(User, "r2_sun off");
        File.SetAttributes(User, FileAttributes.ReadOnly);
        try { Assert.Throws<UnauthorizedAccessException>(() => GameStartupCommands.Prepare(Game, "r2_sun off", Backup)); }
        finally { File.SetAttributes(User, FileAttributes.Normal); }
        Assert.Equal(oldScript, File.ReadAllBytes(Script));
        Assert.Equal("r2_sun off", File.ReadAllText(User));
        var preset = Store.Create("preset", Game, "r2_sun on");
        Store.Apply(preset.Id, Game);
        var active = Assert.Single(Directory.GetFiles(Path.Combine(Library, "Active")));
        Store.SaveCommands(preset.Id, "r2_sun off");
        File.WriteAllText(User, "before failure");
        File.SetAttributes(active, FileAttributes.ReadOnly);
        try { Assert.Throws<IOException>(() => Store.Apply(preset.Id, Game)); }
        finally { File.SetAttributes(active, FileAttributes.Normal); }
        Assert.Equal("before failure", File.ReadAllText(User));
        Assert.Equal("r2_sun on", Store.ActiveCommands(Game));
    }

    [Fact]
    public void ConfiguredAppDataReceivesScriptAndUnrelatedGameIsUnaffected()
    {
        var custom = Path.Combine(_root, "data");
        Directory.CreateDirectory(custom);
        File.WriteAllText(Path.Combine(custom, "user.ltx"), "r2_sun off");
        File.WriteAllText(Path.Combine(Game, "fsgame.ltx"), "$app_data_root$ = true|false|" + custom.Replace('\\', '/') + "/\n");
        GameStartupCommands.Prepare(Game, "r2_sun on", Backup);
        Assert.True(File.Exists(Path.Combine(custom, GameStartupCommands.ScriptName)));
        Assert.False(File.Exists(Script));
        Assert.Equal("r2_sun off\r\n", File.ReadAllText(User));
        Assert.Empty(Store.ActiveCommands(Path.Combine(_root, "other game")));
    }

    [Theory]
    [InlineData("cfg_load user")]
    [InlineData("CFG_LOAD another")]
    [InlineData("cfg_save")]
    [InlineData("quit")]
    [InlineData("load test")]
    [InlineData("start server(test)")]
    [InlineData("-ltx user")]
    [InlineData("cmd.exe /c test")]
    [InlineData("r2_sun on\0quit")]
    [InlineData("g_player_name 😀")]
    public void InvalidStartupInputIsRejectedBeforeAnyWrite(string commands)
    {
        var original = File.ReadAllBytes(User);
        Assert.Throws<ArgumentException>(() => GameStartupCommands.Prepare(Game, commands, Backup));
        Assert.Equal(original, File.ReadAllBytes(User));
        Assert.False(File.Exists(Script));
    }

    [Fact]
    public void LimitsAndCommentLinesAreHandledBeforeWrites()
    {
        Assert.Equal("r2_sun on\nr2_sun off", GameStartupCommands.Normalize("; comment\n\n r2_sun on \r\n// note\nr2_sun off"));
        Assert.Throws<ArgumentException>(() => GameStartupCommands.Normalize("x " + new string('a', 1023)));
        Assert.Throws<ArgumentException>(() => GameStartupCommands.Normalize(string.Join('\n', Enumerable.Repeat("r2_sun on", 513))));
        File.WriteAllText(User, "r2_sun on", Encoding.Unicode);
        var original = File.ReadAllBytes(User);
        Assert.Throws<InvalidDataException>(() => GameStartupCommands.Prepare(Game, "r2_sun off", Backup));
        Assert.Equal(original, File.ReadAllBytes(User));
    }

    [Fact]
    public void Alpha29PresetsWithoutCommandPropertyRemainCompatible()
    {
        var preset = Store.Create("old", Game);
        var path = Path.Combine(Library, preset.Id + ".json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("ConsoleCommands");
        File.WriteAllText(path, json.ToJsonString());
        Assert.Empty(Assert.Single(Store.List()).ConsoleCommands);
        Store.Apply(preset.Id, Game);
        Store.PrepareLaunch(Game);
        Assert.False(File.Exists(Script));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
