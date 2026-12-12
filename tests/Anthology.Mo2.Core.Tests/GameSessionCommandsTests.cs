using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class GameSessionCommandsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "anthology-session-" + Guid.NewGuid().ToString("N"));
    private string Game => Path.Combine(_root, "game");
    private string User => Path.Combine(Game, "appdata", "user.ltx");
    private string Axr => Path.Combine(Game, "gamedata", "configs", "axr_options.ltx");
    private string Bridge => Path.Combine(Game, "gamedata", "scripts", GameSessionCommands.BridgeName);
    private string Data => Path.Combine(Game, "appdata", GameSessionCommands.DataName);
    private string Library => Path.Combine(_root, "library");
    private GameConfigurationPresetStore Store => new(Library);

    public GameSessionCommandsTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(User)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Axr)!);
        File.WriteAllText(User, "r2_sun on\r\n");
        File.WriteAllText(Axr, "[mcm]\nvalue=1");
    }

    [Fact]
    public void BothListsPersistIndependentlyAndBackupRestoresBoth()
    {
        var p = Store.Create("two phases", Game, "r2_sun off", "g_god on");
        Assert.Empty(Store.ActiveSessionCommands(Game));
        Store.Apply(p.Id, Game);
        Assert.Equal("r2_sun off", Store.ActiveCommands(Game));
        Assert.Equal("g_god on", Store.ActiveSessionCommands(Game));
        Store.SaveCommands(p.Id, "r2_sun on", "g_god off");
        Store.Replace(p.Id, Game);
        Assert.Equal("g_god off", Assert.Single(Store.List()).SessionConsoleCommands);
        Store.Rename(p.Id, "renamed");
        Store.SaveCommands(p.Id, "r2_sun off"); // old caller preserves session list
        Assert.Equal("g_god off", Assert.Single(Store.List()).SessionConsoleCommands);
        Store.RestoreBackup(Game);
        Assert.Empty(Store.ActiveCommands(Game));
        Assert.Empty(Store.ActiveSessionCommands(Game));
        Store.Apply(p.Id, Game);
        var next = Store.Create("current", Game);
        Assert.Equal("g_god off", next.SessionConsoleCommands);
    }

    [Fact]
    public void SessionOnlyNeverChangesUserLtxAndEmptyPresetDisablesData()
    {
        var before = File.ReadAllBytes(User);
        var p = Store.Create("session", Game, "", "g_god on\ng_player_name Шура");
        Store.Apply(p.Id, Game);
        Store.PrepareLaunch(Game);
        Assert.Equal(before, File.ReadAllBytes(User));
        Assert.Equal(GameSessionCommands.BridgeBytes(), File.ReadAllBytes(Bridge));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.Equal("g_god on\r\ng_player_name Шура\r\n", File.ReadAllText(Data, Encoding.GetEncoding(1251)));
        var bridgeTime = File.GetLastWriteTimeUtc(Bridge);
        Store.PrepareLaunch(Game);
        Assert.Equal(bridgeTime, File.GetLastWriteTimeUtc(Bridge));
        Store.SaveCommands(p.Id, "", "");
        Store.Apply(p.Id, Game);
        Store.PrepareLaunch(Game);
        Assert.Empty(File.ReadAllBytes(Data));
        Assert.Equal(before, File.ReadAllBytes(User));
    }

    [Fact]
    public void EmptyListsDoNotInstallGameScriptOrCreateData()
    {
        Store.PrepareLaunch(Game);
        Assert.False(File.Exists(Bridge));
        Assert.False(File.Exists(Data));
    }

    [Fact]
    public void CustomAppdataIsUsedForSessionCommands()
    {
        var custom = Path.Combine(_root, "external-appdata");
        Directory.CreateDirectory(custom);
        File.WriteAllText(Path.Combine(custom, "user.ltx"), "r2_sun on");
        File.WriteAllText(Path.Combine(Game, "fsgame.ltx"), "$app_data_root$=true|false|"+custom.Replace('\\','/')+"/\n");
        GameSessionCommands.Prepare(Game, "g_god on");
        Assert.True(File.Exists(Path.Combine(custom, GameSessionCommands.DataName)));
        Assert.False(File.Exists(Data));
    }

    [Fact]
    public void CustomScriptsAliasIsResolvedWithoutOverridingBaseGameScripts()
    {
        File.WriteAllText(Path.Combine(Game, "fsgame.ltx"), "$game_data$=false|true|$fs_root$|custom_data/\n$game_scripts$=true|false|$game_data$|scripts/|*.script\n");
        GameSessionCommands.Prepare(Game, "g_god on");
        Assert.True(File.Exists(Path.Combine(Game, "custom_data", "scripts", GameSessionCommands.BridgeName)));
        Assert.False(File.Exists(Bridge));
    }

    [Fact]
    public void RecursiveScriptAliasFailsWithoutWritingCommands()
    {
        File.WriteAllText(Path.Combine(Game, "fsgame.ltx"), "$game_data$=false|true|$game_scripts$|data/\n");
        Assert.Throws<InvalidDataException>(() => GameSessionCommands.Prepare(Game, "g_god on"));
        Assert.False(File.Exists(Data));
    }

    [Fact]
    public void UnrelatedScriptCollisionStopsBeforeAnyWrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Bridge)!);
        File.WriteAllText(Bridge, "player-owned script");
        Assert.Throws<IOException>(() => GameSessionCommands.Prepare(Game, "g_god on"));
        Assert.Equal("player-owned script", File.ReadAllText(Bridge));
        Assert.False(File.Exists(Data));
    }

    [Fact]
    public void StartupFailureRollsBackNewBridgeAndSessionData()
    {
        Assert.Throws<IOException>(() => GameSessionCommands.Prepare(Game, "g_god on", () => throw new IOException("startup failure")));
        Assert.False(File.Exists(Bridge));
        Assert.True(!File.Exists(Data) || new FileInfo(Data).Length == 0);
        GameSessionCommands.Prepare(Game, "g_god on");
        var before = File.ReadAllBytes(Data);
        Assert.Throws<IOException>(() => GameSessionCommands.Prepare(Game, "g_god off", () => throw new IOException("startup failure")));
        Assert.Equal(before, File.ReadAllBytes(Data));
        Assert.True(File.Exists(Bridge));
    }

    [Fact]
    public void InvalidStartupEncodingRollsBackSessionFilesBeforeLaunch()
    {
        var p = Store.Create("both", Game, "r2_sun off", "g_god on");
        Store.Apply(p.Id, Game);
        File.WriteAllText(User, "r2_sun on", Encoding.Unicode);
        var before = File.ReadAllBytes(User);
        Assert.Throws<InvalidDataException>(() => Store.PrepareLaunch(Game));
        Assert.Equal(before, File.ReadAllBytes(User));
        Assert.False(File.Exists(Bridge));
        Assert.True(!File.Exists(Data) || new FileInfo(Data).Length == 0);
    }

    [Fact]
    public void FailedSessionActivationRollsBackStartupListAndBothConfigs()
    {
        var p = Store.Create("preset", Game, "r2_sun on", "g_god on");
        Store.Apply(p.Id, Game);
        var active = Assert.Single(Directory.GetFiles(Path.Combine(Library, "ActiveSession")));
        Store.SaveCommands(p.Id, "r2_sun off", "g_god off");
        File.WriteAllText(User, "before-user"); File.WriteAllText(Axr, "before-axr");
        File.SetAttributes(active, FileAttributes.ReadOnly);
        try { Assert.Throws<IOException>(() => Store.Apply(p.Id, Game)); }
        finally { File.SetAttributes(active, FileAttributes.Normal); }
        Assert.Equal("r2_sun on", Store.ActiveCommands(Game));
        Assert.Equal("g_god on", Store.ActiveSessionCommands(Game));
        Assert.Equal("before-user", File.ReadAllText(User));
        Assert.Equal("before-axr", File.ReadAllText(Axr));
    }

    [Fact]
    public void Alpha30PresetRetainsItsStartupStageWithoutInventingSessionCommands()
    {
        var p = Store.Create("old", Game, "r2_sun off");
        var path = Path.Combine(Library, p.Id + ".json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("SessionConsoleCommands");
        File.WriteAllText(path, json.ToJsonString());
        Store.Apply(p.Id, Game); Store.PrepareLaunch(Game);
        Assert.Empty(Store.ActiveSessionCommands(Game));
        Assert.Contains(GameStartupCommands.Hook, File.ReadAllText(User));
        Assert.False(File.Exists(Bridge));
    }

    [Theory]
    [InlineData("cfg_load user")]
    [InlineData("g_god on\0bad")]
    public void InvalidSessionListRejectedBeforeActivationOrBridgeWrite(string value)
    {
        Assert.Throws<ArgumentException>(() => Store.Create("invalid", Game, "", value));
        Assert.Throws<ArgumentException>(() => GameSessionCommands.Prepare(Game, value));
        Assert.Empty(Store.List());
        Assert.False(File.Exists(Bridge));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
