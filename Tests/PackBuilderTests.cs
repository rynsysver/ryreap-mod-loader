using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using Ryreap.ModLoader.ViewModels;
using Ryreap.PackBuilderTool;
using Xunit;

namespace Ryreap.ModLoader.Tests;

/// <summary>
/// Pack builder tests. Everything happens in temp folders; installs go to a temp "Packs" folder,
/// never the real %LocalAppData%\Ryreap Mod Loader.
/// </summary>
public sealed class PackBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ryreap-packbuilder-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");
    private string Output => Path.Combine(_root, "out");
    private string Packs => Path.Combine(_root, "data", "Packs");

    public PackBuilderTests()
    {
        Directory.CreateDirectory(Path.Combine(Source, "textures"));
        Directory.CreateDirectory(Path.Combine(Source, "audio"));
        File.WriteAllBytes(Path.Combine(Source, "textures", "skin.png"), RandomBytes(2048, seed: 1));
        File.WriteAllBytes(Path.Combine(Source, "audio", "click.wav"), RandomBytes(512, seed: 2));
        File.WriteAllText(Path.Combine(Source, "readme.txt"), "My test pack");
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        bytes[0] = 0x89; // never starts with "MZ"
        return bytes;
    }

    private PackBuildOptions Options(string id = "ryn.test-pack", string? settings = null, string? source = null, string? output = null) =>
        new(source ?? Source, id, "Ryn Test Pack", "1.2.3", output ?? Output, Author: "Ryn", SettingsFile: settings);

    private static PackManifest ReadManifest(string path) =>
        JsonSerializer.Deserialize<PackManifest>(File.ReadAllBytes(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    // ---- Builds a pack the installer accepts ----

    [Fact]
    public async Task Build_ProducesPackJsonAndZip_ThatTheInstallerAccepts()
    {
        var result = await PackBuilder.BuildAsync(Options());

        Assert.Equal(Path.Combine(Output, "pack.json"), result.ManifestPath);
        Assert.Equal(Path.Combine(Output, "ryn.test-pack-1.2.3.zip"), result.ZipPath);
        var installed = await new PackInstallService(Packs).InstallAsync(result.ZipPath, replaceExisting: false);
        Assert.Equal("ryn.test-pack", installed.Manifest.Id);
        Assert.Equal("15313450", installed.Manifest.GameBuild);
    }

    [Fact]
    public async Task Manifest_HashesSizesAndPaths_MatchTheRealFiles()
    {
        var result = await PackBuilder.BuildAsync(Options());
        var manifest = ReadManifest(result.ManifestPath);

        Assert.Equal(["audio/click.wav", "readme.txt", "textures/skin.png"], manifest.Files.Select(f => f.Path));
        foreach (var file in manifest.Files)
        {
            var real = Path.Combine(Source, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(new FileInfo(real).Length, file.SizeBytes);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(real))), file.Sha256, ignoreCase: true);
        }
        Assert.Equal("Ryn", manifest.Author);
    }

    [Fact]
    public async Task BuildingTwice_GivesIdenticalPackJson()
    {
        var first = File.ReadAllBytes((await PackBuilder.BuildAsync(Options())).ManifestPath);
        var second = File.ReadAllBytes((await PackBuilder.BuildAsync(Options())).ManifestPath);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task RoundTrip_InstallsIntoTempDataFolder_AndCatalogShowsItVerifiedWithNoWarning()
    {
        var result = await PackBuilder.BuildAsync(Options());
        await new PackInstallService(Packs).InstallAsync(result.ZipPath, replaceExisting: false);

        var catalog = await new PackCatalogService(Packs).LoadAsync();
        var pack = catalog["ryn.test-pack"];
        Assert.True(pack.Verification.IsValid);
        Assert.True(File.Exists(Path.Combine(Packs, "ryn.test-pack", "textures", "skin.png")));

        // The same check the app's pack list uses for the "Warning" badge.
        var viewModel = new PackViewModel(new EnabledPack { PackId = pack.Manifest.Id }, pack, new Profile(), () => { });
        Assert.False(viewModel.NeedsWarning);
    }

    // ---- What gets included ----

    [Fact]
    public async Task ExistingPackJson_ZipFiles_AndHiddenFiles_AreNotIncluded()
    {
        File.WriteAllText(Path.Combine(Source, "pack.json"), "{ \"old\": true }");
        File.WriteAllBytes(Path.Combine(Source, "old-build.zip"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(Source, "textures", "backup.ZIP"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(Source, ".DS_Store"), "x");
        var hidden = Path.Combine(Source, "thumbs.db");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var result = await PackBuilder.BuildAsync(Options());

        Assert.Equal(["audio/click.wav", "readme.txt", "textures/skin.png"], ReadManifest(result.ManifestPath).Files.Select(f => f.Path));
        using var zip = ZipFile.OpenRead(result.ZipPath);
        Assert.Equal(["audio/click.wav", "pack.json", "readme.txt", "textures/skin.png"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OutputInsideSource_IsNotPackedOnTheNextBuild()
    {
        var output = Path.Combine(Source, "build");
        var first = await PackBuilder.BuildAsync(Options(output: output));
        var second = await PackBuilder.BuildAsync(Options(output: output));
        Assert.Equal(File.ReadAllBytes(first.ManifestPath), File.ReadAllBytes(second.ManifestPath));
        Assert.DoesNotContain(ReadManifest(second.ManifestPath).Files, f => f.Path.StartsWith("build/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData("hook.dll")]
    [InlineData("run.bat")]
    [InlineData("script.ps1")]
    [InlineData("setup.cmd")]
    [InlineData("macro.vbs")]
    [InlineData("code.js")]
    [InlineData("install.msi")]
    public async Task ExecutablesAndScripts_AreRejected(string fileName)
    {
        File.WriteAllText(Path.Combine(Source, "textures", fileName), "data");
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
        Assert.Contains("data-only", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task ProgramRenamedToLookLikeAnImage_IsRejected()
    {
        File.WriteAllBytes(Path.Combine(Source, "textures", "innocent.png"), [(byte)'M', (byte)'Z', 0x90, 0x00, 1, 2, 3]);
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
        Assert.Contains("Windows program", error.Message);
    }

    [Fact]
    public async Task NestedPackJson_IsRejected()
    {
        File.WriteAllText(Path.Combine(Source, "textures", "pack.json"), "{}");
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
        Assert.Contains("Only one pack.json", error.Message);
    }

    // ---- Rejections ----

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("slash/id")]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("ünïcode")]
    public async Task BadIds_AreRejected(string id)
    {
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options(id: id)));
        Assert.Contains("Invalid pack id", error.Message);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("...")]
    public async Task Installer_RejectsDotOnlyIds_AndLeavesTheDataFolderAlone(string id)
    {
        // A hand-written pack (not from the builder) whose id would point Packs\<id> at the data folder itself.
        var handMade = Path.Combine(_root, "handmade");
        Directory.CreateDirectory(handMade);
        var asset = Path.Combine(handMade, "a.txt");
        File.WriteAllText(asset, "hello");
        var manifest = new { id, name = "Dots", version = "1.0.0", gameBuild = "15313450",
            files = new[] { new { path = "a.txt", sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asset))), sizeBytes = new FileInfo(asset).Length } } };
        File.WriteAllText(Path.Combine(handMade, "pack.json"), JsonSerializer.Serialize(manifest));
        var dataFolder = Path.GetDirectoryName(Packs)!;
        Directory.CreateDirectory(Packs);
        File.WriteAllText(Path.Combine(dataFolder, "profiles.json"), "keep me");

        Assert.False(PackInstallService.IsValidPackId(id));
        await Assert.ThrowsAsync<PackInstallException>(() => new PackInstallService(Packs).InstallAsync(handMade, replaceExisting: true));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(dataFolder, "profiles.json")));
    }

    [Fact]
    public async Task IdAllowedByBuilder_IsAlsoAllowedByInstaller()
    {
        foreach (var id in new[] { "a", "Ryn.Pack_1-2", "x.y.z" })
            Assert.True(PackInstallService.IsValidPackId(id), id);
        await PackBuilder.BuildAsync(Options(id: "Ryn.Pack_1-2"));
    }

    [Fact]
    public async Task EmptyFolder_IsRejected()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(Path.Combine(empty, "sub"));
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options(source: empty)));
        Assert.Contains("no files", error.Message);
    }

    [Fact]
    public async Task FolderWithOnlySkippedFiles_IsRejectedAsEmpty()
    {
        var onlySkipped = Path.Combine(_root, "only-skipped");
        Directory.CreateDirectory(onlySkipped);
        File.WriteAllText(Path.Combine(onlySkipped, "pack.json"), "{}");
        File.WriteAllBytes(Path.Combine(onlySkipped, "a.zip"), [1]);
        await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options(source: onlySkipped)));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("textures/../../outside.png")]
    [InlineData("./skin.png")]
    [InlineData("C:/Windows/skin.png")]
    [InlineData("C:\\Windows\\skin.png")]
    [InlineData("/absolute/skin.png")]
    [InlineData("textures\\skin.png")]
    [InlineData("textures//skin.png")]
    [InlineData("")]
    public void UnsafeOrAbsolutePaths_AreRejected(string path) => Assert.False(PackBuilder.IsAcceptablePackPath(path));

    [Fact]
    public void NormalRelativePath_IsAccepted() => Assert.True(PackBuilder.IsAcceptablePackPath("textures/skins/blue.png"));

    [Fact]
    public async Task JunctionPointingOutsideSource_IsRejected()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "outside the source folder");
        var junction = Path.Combine(Source, "linked");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
            mklink!.WaitForExit();
        if (!Directory.Exists(junction)) return; // junctions unavailable on this machine; nothing to test

        try
        {
            var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
            Assert.Contains("Symbolic links and junctions", error.Message);
        }
        finally
        {
            Directory.Delete(junction); // removes the junction only, not the target
        }
    }

    [Fact]
    public async Task UnreadableFile_GivesClearError()
    {
        var locked = Path.Combine(Source, "textures", "skin.png");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
        Assert.Contains("Could not read textures/skin.png", error.Message);
    }

    [Fact]
    public async Task FailedBuild_DoesNotTouchExistingOutput()
    {
        Directory.CreateDirectory(Output);
        File.WriteAllText(Path.Combine(Output, "pack.json"), "previous");
        File.WriteAllText(Path.Combine(Source, "bad.exe"), "x");

        await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));

        Assert.Equal("previous", File.ReadAllText(Path.Combine(Output, "pack.json")));
        Assert.False(File.Exists(Path.Combine(Output, "ryn.test-pack-1.2.3.zip")));
    }

    [Fact]
    public async Task SelfCheck_BlocksAPackTheInstallerWouldReject_AndWritesNothing()
    {
        // Simulate a builder bug: sneak an unlisted file into the zip after it is written.
        PackBuilder.AfterZipWrittenForTests = zipPath =>
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
            using var writer = new StreamWriter(archive.CreateEntry("unlisted.txt").Open());
            writer.Write("not in pack.json");
        };
        try
        {
            var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options()));
            Assert.Contains("Self-check failed", error.Message);
            Assert.False(Directory.Exists(Output));
        }
        finally
        {
            PackBuilder.AfterZipWrittenForTests = null;
        }
    }

    // ---- Tampering ----

    [Fact]
    public async Task TamperingWithAFileAfterBuilding_MakesValidationFail()
    {
        var result = await PackBuilder.BuildAsync(Options());
        var extracted = Path.Combine(_root, "extracted");
        ZipFile.ExtractToDirectory(result.ZipPath, extracted);
        var target = Path.Combine(extracted, "textures", "skin.png");
        var bytes = File.ReadAllBytes(target);
        bytes[100] ^= 0xFF; // same size, different content
        File.WriteAllBytes(target, bytes);

        var error = await Assert.ThrowsAsync<PackInstallException>(() => new PackInstallService(Packs).InstallAsync(extracted, replaceExisting: false));
        Assert.Contains("SHA-256 mismatch", error.Message);
    }

    [Fact]
    public async Task AddingAnUnlistedFileAfterBuilding_MakesValidationFail()
    {
        var result = await PackBuilder.BuildAsync(Options());
        var extracted = Path.Combine(_root, "extracted");
        ZipFile.ExtractToDirectory(result.ZipPath, extracted);
        File.WriteAllText(Path.Combine(extracted, "extra.txt"), "sneaky");

        await Assert.ThrowsAsync<PackInstallException>(() => new PackInstallService(Packs).InstallAsync(extracted, replaceExisting: false));
    }

    // ---- Optional settings ----

    private string WriteSettings(string json)
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public async Task ValidSettings_AreMergedExactly_AndTheAppLoadsThem()
    {
        var settings = WriteSettings("""
            {
              "settings": [
                { "id": "scale", "label": "Scale", "kind": "number", "minimum": 0.5, "maximum": 2, "step": 0.1, "defaultNumber": 1 },
                { "id": "glow", "label": "Glow", "kind": "toggle", "defaultBoolean": true },
                { "id": "theme", "label": "Theme", "kind": "choice", "defaultText": "mint",
                  "options": [ { "value": "mint", "label": "Mint" }, { "value": "violet", "label": "Violet" } ] },
                { "id": "note", "label": "Note", "kind": "text", "defaultText": "hi" }
              ],
              "keybinds": [ { "id": "toggle-key", "label": "Toggle key", "defaultText": "F8" } ]
            }
            """);

        var result = await PackBuilder.BuildAsync(Options(settings: settings));
        await new PackInstallService(Packs).InstallAsync(result.ZipPath, replaceExisting: false);
        var pack = (await new PackCatalogService(Packs).LoadAsync())["ryn.test-pack"];

        Assert.Equal(["scale", "glow", "theme", "note"], pack.Manifest.Settings.Select(s => s.Id));
        Assert.Equal("toggle-key", Assert.Single(pack.Manifest.Keybinds).Id);
        var viewModel = new PackViewModel(new EnabledPack { PackId = pack.Manifest.Id }, pack, new Profile(), () => { });
        Assert.Equal(5, viewModel.Settings.Count);
        Assert.All(viewModel.Settings, setting => Assert.Null(setting.Error));
    }

    [Theory]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "number", "minimum": 5, "maximum": 1, "defaultNumber": 3 } ] }""", "greater than maximum")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "number", "minimum": 0, "maximum": 10, "defaultNumber": 50 } ] }""", "not valid")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "number", "step": 0, "defaultNumber": 1 } ] }""", "step")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "choice", "defaultText": "red", "options": [ { "value": "blue", "label": "Blue" } ] } ] }""", "not valid")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "choice", "defaultText": "a", "options": [ { "value": "a" }, { "value": "a" } ] } ] }""", "unique")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "choice", "options": [] } ] }""", "at least one option")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "slider" } ] }""", "not a valid setting")]
    [InlineData("""{ "settings": [ { "id": "s", "label": "No kind" } ] }""", "needs a \"kind\"")]
    [InlineData("""{ "settings": [ { "label": "No id", "kind": "toggle", "defaultBoolean": true } ] }""", "needs an \"id\"")]
    [InlineData("""{ "settings": [ { "id": "s", "kind": "toggle", "defaultValue": "maybe" } ] }""", "not valid")]
    [InlineData("""{ "settings": [ { "id": "a", "kind": "text" }, { "id": "a", "kind": "text" } ] }""", "more than once")]
    [InlineData("""{ "keybinds": [ { "id": "k", "kind": "toggle" } ] }""", "keybinds")]
    [InlineData("""{ "keybinds": [ { "id": "k", "defaultText": "ThisKeyNameIsFarTooLongToBeAKeybindName" } ] }""", "too long")]
    [InlineData("""{ "scripts": [] }""", "unknown section")]
    [InlineData("""[ ]""", "must be a JSON object")]
    [InlineData("""{ not json""", "not valid JSON")]
    public async Task InvalidSettings_AreRejected_WithAClearReason(string json, string expected)
    {
        var error = await Assert.ThrowsAsync<PackBuildException>(() => PackBuilder.BuildAsync(Options(settings: WriteSettings(json))));
        Assert.Contains(expected, error.Message);
        Assert.False(Directory.Exists(Output));
    }

    // ---- Command line ----

    [Fact]
    public async Task Cli_Success_ReturnsZero_AndWritesFiles()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await Cli.RunAsync([Source, "--id", "ryn.cli", "--name", "CLI Pack", "--version", "0.1.0", "--out", Output], output, error);

        Assert.Equal(0, code);
        Assert.Contains("Self-check passed", output.ToString());
        Assert.True(File.Exists(Path.Combine(Output, "ryn.cli-0.1.0.zip")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("folder --id x --name n")]
    [InlineData("folder --id x --name n --version 1.0.0 --unknown y")]
    [InlineData("folder --id")]
    [InlineData("folder other --id x --name n --version 1.0.0")]
    public async Task Cli_BadArguments_ReturnTwo(string commandLine)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var code = await Cli.RunAsync(args, new StringWriter(), new StringWriter());
        Assert.Equal(2, code);
    }

    [Fact]
    public async Task Cli_BuildError_ReturnsOne_WithMessage()
    {
        var error = new StringWriter();
        var code = await Cli.RunAsync([Source, "--id", "bad id", "--name", "n", "--version", "1.0.0", "--out", Output], new StringWriter(), error);
        Assert.Equal(1, code);
        Assert.Contains("Invalid pack id", error.ToString());
    }
}
