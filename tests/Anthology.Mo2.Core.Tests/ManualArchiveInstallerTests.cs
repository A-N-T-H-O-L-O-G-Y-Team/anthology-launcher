using System.IO.Compression;
using System.Diagnostics;
using System.Text;
using Anthology.Mo2.Core;

namespace Anthology.Update.Core.Tests;

public sealed class ManualArchiveInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"anthology-manual-archive-{Guid.NewGuid():N}");
    private readonly List<Mo2ManualArchivePackage> _packages = [];

    [Fact]
    public void NestedOptionalVariantsRemainVisibleBesideBaseDataAndOnlySelectedPayloadIsInstalled()
    {
        CreateMo2Instance();
        var package = Inspect(CreateArchive("nested.zip", new Dictionary<string, byte[]>
        {
            ["Bundle/gamedata/configs/base.ltx"] = "base"u8.ToArray(),
            ["Bundle/Options/01 HD/gamedata/configs/base.ltx"] = "HD"u8.ToArray(),
            ["Bundle/Options/02 Low/configs/base.ltx"] = "low"u8.ToArray(),
        }));
        Assert.Equal(new[] { "Bundle", "Bundle/Options/01 HD", "Bundle/Options/02 Low" }, package.Variants.Select(v => v.Path));
        var result = Mo2ArchiveInstaller.InstallVariants(_root, "Profile", package, ["Bundle", "Bundle/Options/01 HD"], "Nested");
        Assert.True(result.Success, result.Message);
        Assert.Equal("HD", File.ReadAllText(Path.Combine(_root, "mods/Nested/gamedata/configs/base.ltx")));
        Assert.False(Directory.Exists(Path.Combine(_root, "mods/Nested/Options")));
    }

    [Fact]
    public void BainVariantsMergeSelectedRootsAndLowerOptionWins()
    {
        CreateMo2Instance();
        var package=Inspect(CreateArchive("bain.zip",new Dictionary<string,byte[]>
        {
            ["Bundle/00 Base/gamedata/scripts/a.script"]="base"u8.ToArray(),
            ["Bundle/01 Compact/gamedata/scripts/a.script"]="compact"u8.ToArray(),
            ["Bundle/01 Compact/gamedata/configs/b.ltx"]="extra"u8.ToArray(),
            ["Bundle/02 Other/gamedata/configs/c.ltx"]="unused"u8.ToArray(),
        }));
        Assert.Equal(3,package.Variants.Count);
        var result=Mo2ArchiveInstaller.InstallVariants(_root,"Profile",package,["Bundle/01 Compact","Bundle/00 Base"],"Combined");
        Assert.True(result.Success,result.Message);
        Assert.Equal("compact",File.ReadAllText(Path.Combine(_root,"mods/Combined/gamedata/scripts/a.script")));
        Assert.True(File.Exists(Path.Combine(_root,"mods/Combined/gamedata/configs/b.ltx")));
        Assert.False(File.Exists(Path.Combine(_root,"mods/Combined/gamedata/configs/c.ltx")));
        Assert.False(Directory.Exists(Path.Combine(_root,"mods/Combined/Bundle")));
    }

    [Theory]
    [InlineData("Option/configs/a.ltx", "Option")]
    [InlineData("Option/gamedata/configs/a.ltx", "Option/gamedata")]
    public void ManualDataRootIsWrappedInGamedata(string entry,string selection)
    {
        CreateMo2Instance();
        var package=Inspect(CreateArchive("data.zip",new Dictionary<string,byte[]>{[entry]="data"u8.ToArray()}));
        var result=Mo2ArchiveInstaller.InstallVariants(_root,"Profile",package,[selection],"Wrapped");
        Assert.True(result.Success,result.Message);
        Assert.Equal("data",File.ReadAllText(Path.Combine(_root,"mods/Wrapped/gamedata/configs/a.ltx")));
    }

    [Fact]
    public void VariantContainerCannotBeInstalledWithoutSelectingItsDataFolder()
    {
        CreateMo2Instance();
        var package=Inspect(CreateArchive("choose.zip",new Dictionary<string,byte[]>{["Bundle/Option/gamedata/a.txt"]="data"u8.ToArray()}));
        var result=Mo2ArchiveInstaller.InstallVariants(_root,"Profile",package,["Bundle"],"Invalid");
        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(_root,"mods/Invalid")));
    }

    [Fact]
    public void InspectManualArchiveBuildsRecursiveCatalogAndSuggestsWrapper()
    {
        var archivePath = CreateArchive("wrapped.zip", new Dictionary<string, byte[]>
        {
            ["Wrapper/gamedata/configs/base.ltx"] = Encoding.UTF8.GetBytes("base"),
            ["Wrapper/gamedata/textures/icon.dds"] = new byte[7],
            ["Wrapper/readme.txt"] = Encoding.UTF8.GetBytes("readme")
        });

        var package = Inspect(archivePath);

        Assert.Equal("Wrapper", package.SuggestedRoot);
        Assert.Equal(3, package.FileCount);
        Assert.Equal(17, package.ExpandedBytes);
        AssertDirectory(package, "", 3, 17);
        AssertDirectory(package, "Wrapper", 3, 17);
        AssertDirectory(package, "Wrapper/gamedata", 2, 11);
        AssertDirectory(package, "Wrapper/gamedata/configs", 1, 4);
        AssertDirectory(package, "Wrapper/gamedata/textures", 1, 7);
    }

    [Fact]
    public void InstallManualArchiveUsesOnlySelectedSourceRoot()
    {
        CreateMo2Instance();
        var archivePath = CreateArchive("choices.zip", new Dictionary<string, byte[]>
        {
            ["Container/Choice A/gamedata/choice.txt"] = Encoding.UTF8.GetBytes("A"),
            ["Container/Choice A/docs/a.txt"] = Encoding.UTF8.GetBytes("docs A"),
            ["Container/Choice B/gamedata/choice.txt"] = Encoding.UTF8.GetBytes("B"),
            ["Container/Choice B/docs/b.txt"] = Encoding.UTF8.GetBytes("docs B")
        });
        var package = Inspect(archivePath);

        var result = Mo2ArchiveInstaller.Install(
            _root,
            "Profile",
            package,
            "Container/Choice B",
            installName: "Selected Choice");

        Assert.True(result.Success, result.Message);
        var installed = Path.Combine(_root, "mods", "Selected Choice");
        Assert.Equal("B", File.ReadAllText(Path.Combine(installed, "gamedata", "choice.txt")));
        Assert.Equal("docs B", File.ReadAllText(Path.Combine(installed, "docs", "b.txt")));
        Assert.False(File.Exists(Path.Combine(installed, "docs", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(installed, "Container")));
        AssertDirectory(package, "Container/Choice B", 2, 7);
    }

    [Fact]
    public void InstallManualArchiveRejectsDirectoryOutsideReviewedCatalog()
    {
        CreateMo2Instance();
        var package = Inspect(CreateArchive("invalid-root.zip", new Dictionary<string, byte[]>
        {
            ["Option/gamedata/file.txt"] = Encoding.UTF8.GetBytes("payload")
        }));

        Assert.Throws<ArgumentException>(() => Mo2ArchiveInstaller.Install(
            _root,
            "Profile",
            package,
            "Missing"));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_root, "mods")));
    }

    [Fact]
    public void InspectArchiveRoutesFomodToInteractivePackage()
    {
        var archivePath = CreateArchive("routed-fomod.zip", new Dictionary<string, byte[]>
        {
            ["fomod/ModuleConfig.xml"] = Encoding.UTF8.GetBytes(
                """
                <?xml version="1.0" encoding="utf-8"?>
                <config>
                  <moduleName>Routed FOMOD</moduleName>
                  <requiredInstallFiles>
                    <file source="payload/file.ltx" destination="gamedata/configs/file.ltx" />
                  </requiredInstallFiles>
                </config>
                """),
            ["payload/file.ltx"] = Encoding.UTF8.GetBytes("payload")
        });

        var inspection = Mo2ArchiveInstaller.InspectArchive(archivePath);

        Assert.True(inspection.Success, inspection.Message);
        Assert.True(inspection.IsFomod);
        Assert.Null(inspection.ManualPackage);
        using var package = Assert.IsType<FomodPackage>(inspection.Package);
        Assert.Equal("Routed FOMOD", package.Module.Name);
    }

    [Fact]
    public void InspectArchiveRoutesArchiveWithoutGamedataToManualRootSelection()
    {
        CreateMo2Instance();
        var archivePath = CreateArchive("routed-manual.zip", new Dictionary<string, byte[]>
        {
            ["Package/Variant A/configs/variant.ltx"] = Encoding.UTF8.GetBytes("A"),
            ["Package/Variant B/textures/variant.dds"] = Encoding.UTF8.GetBytes("B")
        });

        var inspection = Mo2ArchiveInstaller.InspectArchive(archivePath);

        Assert.True(inspection.Success, inspection.Message);
        Assert.False(inspection.IsFomod);
        Assert.Null(inspection.Package);
        using var package = Assert.IsType<Mo2ManualArchivePackage>(inspection.ManualPackage);
        Assert.Equal(string.Empty, package.SuggestedRoot);
        Assert.Contains(package.Directories, item => item.Path == "Package/Variant B");

        var result = Mo2ArchiveInstaller.Install(
            _root,
            "Profile",
            package,
            "Package/Variant B",
            installName: "Selected Without Gamedata");

        Assert.True(result.Success, result.Message);
        var installed = Path.Combine(_root, "mods", "Selected Without Gamedata");
        Assert.Equal("B", File.ReadAllText(Path.Combine(installed, "textures", "variant.dds")));
        Assert.False(Directory.Exists(Path.Combine(installed, "Package")));
    }

    [Fact]
    public void NativeSevenZipManualInstallPreservesCyrillicAndSelectedRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CreateMo2Instance();
        var inputRoot = Path.Combine(_root, "native-input");
        var selected = Path.Combine(inputRoot, "Обёртка", "Вариант Б", "gamedata");
        Directory.CreateDirectory(selected);
        File.WriteAllText(Path.Combine(selected, "проверка.txt"), "данные", Encoding.UTF8);
        var archivePath = Path.Combine(_root, "кириллица.7z");
        CreateNativeSevenZip(inputRoot, archivePath, "Обёртка");

        var package = Inspect(archivePath);
        var result = Mo2ArchiveInstaller.Install(
            _root,
            "Profile",
            package,
            "Обёртка/Вариант Б",
            installName: "Native 7z");

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            "данные",
            File.ReadAllText(Path.Combine(_root, "mods", "Native 7z", "gamedata", "проверка.txt"), Encoding.UTF8));
        Assert.Empty(Directory.EnumerateDirectories(
            Path.Combine(_root, "mods", "Native 7z"),
            ".__anthology_7z_*"));
    }

    [Fact]
    public void NativeSevenZipFomodReadsCyrillicArtworkAndEmptyMo2Pattern()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CreateMo2Instance();
        var inputRoot = Path.Combine(_root, "native-fomod-input");
        var fomodRoot = Path.Combine(inputRoot, "FOMOD");
        Directory.CreateDirectory(fomodRoot);
        var payloadRoot = Path.Combine(inputRoot, "Данные");
        Directory.CreateDirectory(payloadRoot);
        File.WriteAllText(Path.Combine(payloadRoot, "АК-107.ltx"), "installed", Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(fomodRoot, "ModuleConfig.xml"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <config>
              <moduleName>Нативный FOMOD</moduleName>
              <moduleImage path="FOMOD\АК-107.png" />
              <requiredInstallFiles><file source="Данные\АК-107.ltx" destination="gamedata\configs\АК-107.ltx" /></requiredInstallFiles>
              <conditionalFileInstalls><patterns><pattern /></patterns></conditionalFileInstalls>
            </config>
            """,
            Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(fomodRoot, "АК-107.png"), [1, 2, 3, 4]);
        var archivePath = Path.Combine(_root, "нативный-fomod.7z");
        CreateNativeSevenZip(inputRoot, archivePath, "FOMOD", "Данные");

        var inspection = Mo2ArchiveInstaller.InspectFomod(archivePath);
        Assert.True(inspection.Success, inspection.Message);
        using var package = Assert.IsType<FomodPackage>(inspection.Package);
        Assert.Equal("Нативный FOMOD", package.Module.Name);
        Assert.Empty(package.Module.ConditionalInstalls);
        Assert.Equal([1, 2, 3, 4], FomodArchiveReader.ReadAsset(package, "FOMOD/АК-107.png"));

        var plan = FomodEngine.BuildPlan(package);
        var result = Mo2ArchiveInstaller.InstallFomod(
            _root,
            "Profile",
            package,
            plan,
            installName: "Нативный FOMOD");

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            "installed",
            File.ReadAllText(
                Path.Combine(_root, "mods", "Нативный FOMOD", "gamedata", "configs", "АК-107.ltx"),
                Encoding.UTF8));
    }

    private Mo2ManualArchivePackage Inspect(string archivePath)
    {
        var package = Mo2ArchiveInstaller.InspectManualArchive(archivePath);
        _packages.Add(package);
        return package;
    }

    private static void AssertDirectory(
        Mo2ManualArchivePackage package,
        string path,
        int fileCount,
        long expandedBytes)
    {
        var directory = Assert.Single(package.Directories, item => item.Path == path);
        Assert.Equal(fileCount, directory.FileCount);
        Assert.Equal(expandedBytes, directory.ExpandedBytes);
    }

    private string CreateArchive(string fileName, IReadOnlyDictionary<string, byte[]> entries)
    {
        Directory.CreateDirectory(_root);
        var archivePath = Path.Combine(_root, fileName);
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        foreach (var pair in entries)
        {
            var entry = archive.CreateEntry(pair.Key);
            using var output = entry.Open();
            output.Write(pair.Value);
        }
        return archivePath;
    }

    private void CreateMo2Instance()
    {
        var profile = Path.Combine(_root, "profiles", "Profile");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(Path.Combine(_root, "mods"));
        File.WriteAllText(Path.Combine(_root, "ModOrganizer.exe"), string.Empty);
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# generated\n");
        File.WriteAllText(Path.Combine(_root, "ModOrganizer.ini"), "[General]\n");
    }

    private static void CreateNativeSevenZip(
        string sourceRoot,
        string archivePath,
        params string[] entryNames)
    {
        var tarPath = Path.Combine(Environment.SystemDirectory, "tar.exe");
        Assert.True(File.Exists(tarPath), $"Системный распаковщик Windows не найден: {tarPath}");
        var startInfo = new ProcessStartInfo
        {
            FileName = tarPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-a", "-cf", archivePath, "-C", sourceRoot }.Concat(entryNames))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        Assert.Equal(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, File.ReadAllBytes(archivePath)[..6]);
    }

    public void Dispose()
    {
        foreach (var package in _packages)
        {
            package.Dispose();
        }
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
