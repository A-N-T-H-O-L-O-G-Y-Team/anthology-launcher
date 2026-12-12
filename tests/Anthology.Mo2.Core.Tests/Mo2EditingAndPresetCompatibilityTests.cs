using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class Mo2EditingAndPresetCompatibilityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "anthology-mo2-edit-" + Guid.NewGuid().ToString("N"));
    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false)); return path;
    }

    [Fact]
    public void RenameChangesEveryProfileAndPreservesPriorityEnabledFlagsAndBytes()
    {
        Write("mods/Старый мод/gamedata/test.ltx", "payload");
        var first = Write("profiles/HARD/modlist.txt", "# comment\r\n+Старый мод\r\n-other\r\n");
        var second = Write("profiles/EASY/modlist.txt", "-Старый мод\n+other\n");
        Mo2ModOperations.Rename(_root, "Старый мод", "Новое имя");
        Assert.False(Directory.Exists(Path.Combine(_root, "mods/Старый мод")));
        Assert.Equal("payload", File.ReadAllText(Path.Combine(_root, "mods/Новое имя/gamedata/test.ltx")));
        Assert.Equal("# comment\r\n+Новое имя\r\n-other\r\n", File.ReadAllText(first));
        Assert.Equal("-Новое имя\n+other\n", File.ReadAllText(second));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(first)!, "*.anthology-backup-*"));
    }

    [Fact]
    public void RenameCollisionDoesNotTouchAnyProfileOrPayload()
    {
        Write("mods/old/a", "old"); Write("mods/new/a", "new");
        var profile=Write("profiles/HARD/modlist.txt", "+old\n");
        Assert.Throws<IOException>(()=>Mo2ModOperations.Rename(_root,"old","new"));
        Assert.Equal("+old\n",File.ReadAllText(profile));
        Assert.Equal("old",File.ReadAllText(Path.Combine(_root,"mods/old/a")));
    }

    [Fact]
    public void RenameSectionPreservesChildrenAndUpdatesEveryProfile()
    {
        Write("mods/Visual_separator/meta.ini", "[General]\nnotes=Section\n");
        var first = Write("profiles/HARD/modlist.txt", "# comment\r\n+Texture\r\n-Visual_separator\r\n+Base\r\n");
        var second = Write("profiles/EASY/modlist.txt", "-Texture\n-Visual_separator\n");
        Mo2ModOperations.Rename(_root, "Visual_separator", "Графика_separator");
        Assert.Equal("# comment\r\n+Texture\r\n-Графика_separator\r\n+Base\r\n", File.ReadAllText(first));
        Assert.Equal("-Texture\n-Графика_separator\n", File.ReadAllText(second));
        Assert.True(File.Exists(Path.Combine(_root, "mods/Графика_separator/meta.ini")));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(first)!, "*.anthology-backup-*"));
    }

    [Fact]
    public void RenameRejectsNameAlreadyReferencedInAnotherProfile()
    {
        Write("mods/old/a", "old");
        var profile = Write("profiles/HARD/modlist.txt", "+old\n");
        Write("profiles/EASY/modlist.txt", "-NEW\n");
        Assert.Throws<IOException>(() => Mo2ModOperations.Rename(_root, "old", "new"));
        Assert.Equal("+old\n", File.ReadAllText(profile));
        Assert.True(Directory.Exists(Path.Combine(_root, "mods/old")));
    }

    [Fact]
    public void CompatiblePresetKeepsQuotedSemicolonsAndDoesNotReplacePersonalConsoleBindings()
    {
        var axr = CompatiblePresetSettings.Merge(Encoding.UTF8.GetBytes("[options]\ntext = \"a;b\" ; note\n"),
            Encoding.UTF8.GetBytes("[options]\ntext = \"c;d\" ; author\n"), false);
        Assert.Equal("[options]\ntext = \"c;d\" ; note\n", Encoding.UTF8.GetString(axr));
        var user = Encoding.UTF8.GetBytes("bind_console r2_sun on kF5\n");
        Assert.Equal(user, CompatiblePresetSettings.Merge(user, Encoding.UTF8.GetBytes("bind_console r2_sun off kF6\n"), true));
    }

    [Fact]
    public void HiddenAndDisabledSourcesRemainVisibleButCannotWin()
    {
        var low=Write("mods/low/gamedata/file.ltx","low");
        var high=Write("mods/high/gamedata/file.ltx","high");
        Write("mods/disabled/gamedata/file.ltx","disabled");
        var profile=new Mo2ProfileSnapshot("HARD","",[
            new("low",true,false,false,0,Path.Combine(_root,"mods/low")),
            new("high",true,false,false,1,Path.Combine(_root,"mods/high")),
            new("disabled",false,false,false,2,Path.Combine(_root,"mods/disabled"))]);
        var instance=new Mo2InstanceSnapshot(true,_root,"HARD",["HARD"],[],"ready");
        var hidden=Mo2ModOperations.SetHidden(_root,null,high,true);
        var entries=Mo2ContentIndex.Build(instance,profile).SearchAll("file.ltx");
        Assert.Equal(3,entries.Count);
        Assert.Equal(Path.GetFullPath(low),Path.GetFullPath(Assert.Single(entries,e=>e.IsWinner).FullPath!));
        Assert.True(Assert.Single(entries,e=>e.Source=="high").IsHidden);
        Assert.False(Assert.Single(entries,e=>e.Source=="disabled").IsEnabled);
        Mo2ModOperations.SetHidden(_root,null,hidden,false);
        Assert.Equal(Path.GetFullPath(high),Path.GetFullPath(Assert.Single(Mo2ContentIndex.Build(instance,profile).SearchAll("file.ltx"),e=>e.IsWinner).FullPath!));
    }

    [Fact]
    public void HidingDoesNotOverwriteExistingHiddenCopyOrEscapeRoots()
    {
        var file=Write("mods/test/a.ltx","active"); Write("mods/test/a.ltx.mohidden","hidden");
        Assert.Throws<IOException>(()=>Mo2ModOperations.SetHidden(_root,null,file,true));
        Assert.Throws<IOException>(()=>Mo2ModOperations.SetHidden(_root,null,Write("private.txt","private"),true));
        Assert.Equal("active",File.ReadAllText(file));
    }

    [Fact]
    public void CompatibleUserPresetPreservesMachineSettingsAndExistingSchema()
    {
        var current=Encoding.UTF8.GetBytes("vid_mode 1920x1080\r\nrenderer renderer_r4\r\nr2_sun_shafts st_opt_low ; player comment\r\nbind jump kSPACE\r\n");
        var preset=Encoding.UTF8.GetBytes("vid_mode 3840x2160\nrenderer renderer_r2\nr2_sun_shafts st_opt_high\nbind jump kJ\nabsent_addon 42\n");
        var merged=Encoding.UTF8.GetString(CompatiblePresetSettings.Merge(current,preset,true));
        Assert.Contains("vid_mode 1920x1080\r\n",merged);
        Assert.Contains("renderer renderer_r4\r\n",merged);
        Assert.Contains("r2_sun_shafts st_opt_high ; player comment\r\n",merged);
        Assert.Contains("bind jump kJ\r\n",merged);
        Assert.DoesNotContain("absent_addon",merged);
    }

    [Fact]
    public void CompatibleAxrPresetPreservesCp1251CommentsAndOnlyChangesExistingSectionKeys()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp=Encoding.GetEncoding(1251);
        var current=cp.GetBytes("; Настройки игрока\r\n[options]\r\nquality = 1 ; свой комментарий\r\n[other]\r\nquality = 5\r\n");
        var preset=Encoding.UTF8.GetBytes("[options]\nquality = 3\nnew_mod = true\n");
        var text=cp.GetString(CompatiblePresetSettings.Merge(current,preset,false));
        Assert.Contains("quality = 3 ; свой комментарий\r\n",text);
        Assert.Contains("[other]\r\nquality = 5",text);
        Assert.Contains("; Настройки игрока",text);
        Assert.DoesNotContain("new_mod",text);
    }

    public void Dispose(){if(Directory.Exists(_root))Directory.Delete(_root,true);}
}
