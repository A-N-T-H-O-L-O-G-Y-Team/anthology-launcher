using System.Buffers.Binary;
using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class AnomalyKeyBindingsTests
{
    private const string Menu = """
        <keybingidg>
          <group name="kb_grp_movement">
            <command id="kb_jump" exe="jump"/>
            <command id="kb_freelook" exe="freelook"/>
          </group>
          <group name="kb_grp_weapons"><command id="kb_fire" exe="wpn_fire"/></group>
        </keybingidg>
        """;

    [Fact]
    public void ReadsAuthoredActionsIncludingUnassignedPrimaryAndSecondaryBindings()
    {
        using var env = new TestEnvironment();
        env.Write("appdata/user.ltx", "bind jump kSPACE\nbind_sec jump kJ\n");
        env.Write("gamedata/configs/ui/ui_keybinding.xml", Menu);
        env.Write("gamedata/configs/text/rus/keys.xml", """
            <string_table>
              <string id="kb_grp_movement"><text>Движение</text></string>
              <string id="kb_jump"><text>Прыжок</text></string>
              <string id="kb_freelook"><text>Свободный обзор</text></string>
            </string_table>
            """);
        env.Write("gamedata/scripts/ui_options.script", "options={{id='control',gr={{id='general',gr={{id='mouse_sens',type='track'}}}}}}");

        var settings = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root).AnomalySettings;

        Assert.Equal(6, settings.Count);
        var jump = Assert.Single(settings, entry => entry.Key == "bind/jump");
        Assert.Equal("Прыжок — основная", jump.DisplayName);
        Assert.Equal("Движение", jump.MenuDisplayName);
        Assert.Equal("control/keybind/movement", jump.MenuPath);
        Assert.Equal("kSPACE", jump.Value);
        Assert.Equal("game_keybind", jump.ControlType);
        Assert.Contains(jump.Choices!, choice => choice.Value == "mouse1" && choice.Label.Contains("левая", StringComparison.Ordinal));
        Assert.Equal("kJ", settings.Single(entry => entry.Key == "bind_sec/jump").Value);
        Assert.Equal("none", settings.Single(entry => entry.Key == "bind/freelook").Value);
        Assert.Equal("none", settings.Single(entry => entry.Key == "bind_sec/wpn_fire").Value);
    }

    [Fact]
    public void AddsPreviouslyUnassignedBindingsAndUnbindsWithoutLosingCommentsOrEncoding()
    {
        using var env = new TestEnvironment();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(1251);
        const string original = "; комментарий\r\ndefault_controls\r\nbind jump kSPACE ; прыжок\r\nbind_sec jump kJ\r\nrenderer renderer_r4\r\n";
        env.Write("appdata/user.ltx", original, encoding);
        env.Write("gamedata/configs/ui/ui_keybinding.xml", Menu);
        var snapshot = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root);
        snapshot.AnomalySettings.Single(entry => entry.Key == "bind/jump").Value = "none";
        snapshot.AnomalySettings.Single(entry => entry.Key == "bind/freelook").Value = "kLCONTROL";
        snapshot.AnomalySettings.Single(entry => entry.Key == "bind_sec/wpn_fire").Value = "mouse4";

        var result = AnomalyConfigurationManager.Save(snapshot);

        Assert.True(result.Success, result.Message);
        var backup = Assert.Single(result.BackupPaths!);
        Assert.Equal(encoding.GetBytes(original), File.ReadAllBytes(backup));
        var written = encoding.GetString(File.ReadAllBytes(env.UserPath));
        Assert.Contains("; комментарий\r\n", written);
        Assert.Contains("; прыжок\r\n", written);
        Assert.Contains("bind_sec jump kJ\r\n", written);
        Assert.Contains("renderer renderer_r4\r\n", written);
        Assert.Contains("unbind jump\r\n", written);
        Assert.Contains("bind freelook kLCONTROL\r\n", written);
        Assert.Contains("bind_sec wpn_fire mouse4\r\n", written);
        Assert.StartsWith(original, written, StringComparison.Ordinal);
        Assert.Equal(0, snapshot.DirtyCount);
        var reloaded = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root);
        Assert.Equal("none", reloaded.AnomalySettings.Single(entry => entry.Key == "bind/jump").Value);
        Assert.Equal("kJ", reloaded.AnomalySettings.Single(entry => entry.Key == "bind_sec/jump").Value);
        Assert.Equal("mouse4", reloaded.AnomalySettings.Single(entry => entry.Key == "bind_sec/wpn_fire").Value);
    }

    [Fact]
    public void ReplaysDefaultsResetAndUnbindSeparatelyForBothSlots()
    {
        using var env = new TestEnvironment();
        env.Write("gamedata/configs/ui/ui_keybinding.xml", Menu);
        env.Write("gamedata/configs/default_controls.ltx", "bind jump kSPACE\nbind_sec jump kJ\nbind wpn_fire mouse1\n");
        env.Write("appdata/user.ltx", "bind jump kT\ndefault_controls\nunbind_sec jump\nbind jump kU\nbind jump kV\n");
        var settings = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root).AnomalySettings;

        var jump = settings.Single(entry => entry.Key == "bind/jump");
        Assert.Equal("kV", jump.Value);
        Assert.Equal("kSPACE", jump.DefaultValue);
        Assert.Equal("none", settings.Single(entry => entry.Key == "bind_sec/jump").Value);
        Assert.Equal("mouse1", settings.Single(entry => entry.Key == "bind/wpn_fire").Value);
        env.Write("appdata/user.ltx", "default_controls\nunbindall\nbind freelook kR\n");
        settings = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root).AnomalySettings;
        Assert.Equal("none", settings.Single(entry => entry.Key == "bind/jump").Value);
        Assert.Equal("kR", settings.Single(entry => entry.Key == "bind/freelook").Value);
    }

    [Fact]
    public void ReplaysConflictingAssignmentsLikeTheGameWithoutRestoringPreviouslyUnboundKeysOnSave()
    {
        using var env = new TestEnvironment();
        env.Write("gamedata/configs/ui/ui_keybinding.xml", Menu);
        env.Write("gamedata/configs/default_controls.ltx", "bind jump kSPACE\nbind_sec jump kJ\n");
        env.Write("appdata/user.ltx", "default_controls\nbind freelook kSPACE\nbind_sec freelook kSPACE\n");
        var snapshot = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root);
        Assert.Equal("none", snapshot.AnomalySettings.Single(entry => entry.Key == "bind/jump").Value);
        Assert.Equal("kSPACE", snapshot.AnomalySettings.Single(entry => entry.Key == "bind_sec/freelook").Value);
        snapshot.AnomalySettings.Single(entry => entry.Key == "bind/freelook").Value = "kR";
        snapshot.AnomalySettings.Single(entry => entry.Key == "bind_sec/freelook").Value = "none";

        Assert.True(AnomalyConfigurationManager.Save(snapshot).Success);

        var reloaded = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root);
        Assert.Equal("none", reloaded.AnomalySettings.Single(entry => entry.Key == "bind/jump").Value);
        Assert.Equal("kR", reloaded.AnomalySettings.Single(entry => entry.Key == "bind/freelook").Value);
        Assert.Equal("none", reloaded.AnomalySettings.Single(entry => entry.Key == "bind_sec/freelook").Value);
    }

    [Fact]
    public void RejectsInvalidGameKeyBeforeWriting()
    {
        using var env = new TestEnvironment();
        env.Write("appdata/user.ltx", "bind jump kSPACE\n");
        var original = File.ReadAllBytes(env.UserPath);
        var snapshot = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root);
        snapshot.AnomalySettings.Single().Value = "kJ;quit";

        var result = AnomalyConfigurationManager.Save(snapshot);

        Assert.False(result.Success);
        Assert.Equal(original, File.ReadAllBytes(env.UserPath));
        Assert.Empty(result.BackupPaths!);
    }

    [Fact]
    public void UsesDatabaseMenuAndOnlyEnabledModOverrides()
    {
        using var env = new TestEnvironment();
        env.Write("appdata/user.ltx", "bind jump kSPACE\n");
        env.WriteArchive("configs/ui/ui_keybinding.xml", Menu);
        env.WriteMo2("ModOrganizer.ini", "[General]\nselected_profile=Test\n");
        env.WriteMo2("profiles/Test/modlist.txt", "+Active\n-Disabled\n");
        env.WriteMo2("mods/Active/gamedata/configs/ui/ui_keybinding.xml", "<keybingidg><group name='kb_grp_movement'><command id='kb_jump' exe='jump'/><command id='kb_bullet_time' exe='custom25'/></group></keybingidg>");
        env.WriteMo2("mods/Disabled/gamedata/configs/ui/ui_keybinding.xml", "<keybingidg><group name='unused'><command id='bad' exe='custom24'/></group></keybingidg>");

        var settings = AnomalyConfigurationManager.Load(env.GameRoot, env.Mo2Root).AnomalySettings;

        Assert.Equal(4, settings.Count);
        Assert.Contains(settings, entry => entry.Key == "bind/custom25");
        Assert.DoesNotContain(settings, entry => entry.Key == "bind/custom24");
        var baseSettings = AnomalyConfigurationManager.Load(env.GameRoot, null).AnomalySettings;
        Assert.Equal(6, baseSettings.Count);
        Assert.Contains(baseSettings, entry => entry.Key == "bind/freelook");
    }

    [Theory]
    [InlineData("KeyL", "kL", "38")]
    [InlineData("ControlRight", "kRCONTROL", "157")]
    [InlineData("NumpadEnter", "kNUMPADENTER", "156")]
    [InlineData("Unidentified", null, null)]
    public void ConvertsPhysicalBrowserCodesToDistinctGameAndDikFormats(string code, string? token, string? dik)
    {
        Assert.Equal(token, AnomalyKeyBindings.GameKeyFromBrowserCode(code));
        Assert.Equal(dik, AnomalyKeyBindings.DikFromBrowserCode(code));
        Assert.Equal("L", AnomalyKeyBindings.DikChoices.Single(choice => choice.Value == "38").Label);
        Assert.Equal("W", AnomalyKeyBindings.GameKeyChoices.Single(choice => choice.Value == "kW").Label);
    }

    private sealed class TestEnvironment : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "AnthologyKeyBindingTests", Guid.NewGuid().ToString("N"));
        public string GameRoot => Path.Combine(Root, "game");
        public string Mo2Root => Path.Combine(Root, "mo2");
        public string UserPath => Path.Combine(GameRoot, "appdata", "user.ltx");

        public void Write(string relative, string text, Encoding? encoding = null) => WriteAt(GameRoot, relative, text, encoding);
        public void WriteMo2(string relative, string text) => WriteAt(Mo2Root, relative, text);

        private static void WriteAt(string root, string relative, string text, Encoding? encoding = null)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        }

        public void WriteArchive(string name, string text)
        {
            var path = Path.Combine(GameRoot, "db", "configs", "configs.xdb0");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            var content = Encoding.UTF8.GetBytes(text);
            WriteUInt32(stream, 0);
            WriteUInt32(stream, checked((uint)content.Length));
            stream.Write(content);
            var nameBytes = Encoding.UTF8.GetBytes(name.Replace('/', '\\'));
            WriteUInt32(stream, 1);
            WriteUInt32(stream, checked((uint)(18 + nameBytes.Length)));
            Span<byte> size = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(size, checked((ushort)(16 + nameBytes.Length)));
            stream.Write(size);
            WriteUInt32(stream, checked((uint)content.Length));
            WriteUInt32(stream, checked((uint)content.Length));
            WriteUInt32(stream, 0);
            stream.Write(nameBytes);
            WriteUInt32(stream, 8);
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
}
