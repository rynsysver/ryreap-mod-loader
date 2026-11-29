using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using Ryreap.ModLoader.Tests.Mocks;
using Ryreap.ModLoader.ViewModels;
using Ryreap.PackBuilderTool;
using Xunit;

namespace Ryreap.ModLoader.Tests;

/// <summary>
/// Pack repository tests. HTTP is faked in memory (no real network), and installs go to a temp Packs folder.
/// </summary>
public sealed class PackRepositoryTests : IDisposable
{
    private const string Base = "https://packs.example.test/repo/";
    private const string IndexUrl = Base + "index.json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ryreap-repo-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHttpHandler _http = new();
    private string Packs => Path.Combine(_root, "data", "Packs");
    private string SettingsPath => Path.Combine(_root, "data", "settings.json");

    public PackRepositoryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    // ---- Helpers ----

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>A valid data-only pack zip made with the real pack builder.</summary>
    private async Task<byte[]> BuildValidPackAsync(string id = "ryn.repo-pack", string version = "1.0.0")
    {
        var source = Path.Combine(_root, "src-" + id);
        Directory.CreateDirectory(Path.Combine(source, "textures"));
        await File.WriteAllBytesAsync(Path.Combine(source, "textures", "hat.png"), [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        var result = await PackBuilder.BuildAsync(new PackBuildOptions(source, id, "Repo Pack", version, Path.Combine(_root, "out-" + id)));
        return await File.ReadAllBytesAsync(result.ZipPath);
    }

    /// <summary>
    /// A hand-made pack zip (not from the builder, which would refuse these), with correct per-file hashes in pack.json,
    /// so only the installer's own rules can stop it.
    /// </summary>
    private byte[] HandMadePack(string id, params (string ManifestPath, string ZipPath, byte[] Content)[] files)
    {
        var zipPath = Path.Combine(_root, $"handmade-{Guid.NewGuid():N}.zip");
        var manifest = new
        {
            id, name = "Hand made", version = "1.0.0", gameBuild = "15313450",
            files = files.Select(f => new { path = f.ManifestPath, sha256 = Sha(f.Content), sizeBytes = f.Content.LongLength }).ToArray()
        };
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("pack.json").Open())) writer.Write(JsonSerializer.Serialize(manifest));
            foreach (var file in files)
                using (var stream = archive.CreateEntry(file.ZipPath).Open()) stream.Write(file.Content);
        }
        return File.ReadAllBytes(zipPath);
    }

    private static string IndexJson(params object[] packs) => JsonSerializer.Serialize(new { name = "Test repository", packs });

    private static object Entry(string id, string url, string sha256, long? sizeBytes = null, string version = "1.0.0") =>
        new { id, name = $"Pack {id}", version, author = "Ryn", description = "A test pack.", url, sha256, sizeBytes };

    private PackRepositoryClient Client(PackRepositoryLimits? limits = null) => new(_http, limits);

    private async Task<(PackRepositoryViewModel ViewModel, List<int> Reloads, List<PackManifest> ReplacePrompts)> CreateViewModelAsync(
        bool confirmReplace = true, PackRepositoryLimits? limits = null, AppSettingsSession? session = null)
    {
        var reloads = new List<int>();
        var prompts = new List<PackManifest>();
        var installService = new PackInstallService(Packs);
        var viewModel = new PackRepositoryViewModel(
            session ?? new AppSettingsSession(new AppSettingsStore(SettingsPath)),
            Client(limits), installService,
            installedPackIds: () => Directory.Exists(Packs) ? Directory.GetDirectories(Packs).Select(path => Path.GetFileName(path)!).ToList() : [],
            confirmReplace: manifest => { prompts.Add(manifest); return confirmReplace; },
            onInstalled: () => { reloads.Add(1); return Task.CompletedTask; },
            downloadTempDirectory: DownloadTemp);
        await viewModel.InitializeAsync();
        return (viewModel, reloads, prompts);
    }

    private async Task<PackRepositoryViewModel> BrowseToAsync(PackRepositoryViewModel viewModel, string packId)
    {
        await viewModel.AddRepositoryAsync(IndexUrl);
        await viewModel.BrowseAsync();
        viewModel.SelectedPack = viewModel.Packs.Single(p => p.Id == packId);
        return viewModel;
    }

    private bool PackInstalled(string id) => Directory.Exists(Path.Combine(Packs, id));
    /// <summary>This test's own download folder, so leftovers from other runs can't affect the check.</summary>
    private string DownloadTemp => Path.Combine(_root, "downloads");
    private string[] LeftoverRepoTempFiles() => Directory.Exists(DownloadTemp) ? Directory.GetFiles(DownloadTemp) : [];

    // ---- Index ----

    [Fact]
    public async Task ValidIndex_ParsesEntries_AndResolvesRelativeUrls()
    {
        _http.ServeText(IndexUrl, IndexJson(
            Entry("ryn.alpha", "packs/alpha-1.0.0.zip", new string('a', 64), 1234),
            Entry("ryn.beta", "https://cdn.example.test/beta.zip", new string('B', 64))));

        var index = await Client().FetchIndexAsync(IndexUrl);

        Assert.Equal("Test repository", index.Name);
        Assert.Equal(["ryn.alpha", "ryn.beta"], index.Packs.Select(p => p.Id));
        Assert.Equal(Base + "packs/alpha-1.0.0.zip", index.Packs[0].DownloadUri!.AbsoluteUri);
        Assert.Equal("https://cdn.example.test/beta.zip", index.Packs[1].DownloadUri!.AbsoluteUri);
        Assert.Equal(1234, index.Packs[0].SizeBytes);
        Assert.Empty(index.Notes);
    }

    [Fact]
    public async Task BadEntries_AreSkipped_WithReasons_GoodOnesKept()
    {
        _http.ServeText(IndexUrl, IndexJson(
            Entry("ok.pack", "ok.zip", new string('c', 64)),
            Entry("..", "dots.zip", new string('c', 64)),
            Entry("bad.hash", "x.zip", "not-a-hash"),
            Entry("plain.http", "http://insecure.example.test/p.zip", new string('c', 64)),
            Entry("ok.pack", "dup.zip", new string('c', 64))));

        var index = await Client().FetchIndexAsync(IndexUrl);

        Assert.Equal("ok.pack", Assert.Single(index.Packs).Id);
        Assert.Equal(4, index.Notes.Count);
        Assert.Contains(index.Notes, n => n.Contains("invalid or missing id"));
        Assert.Contains(index.Notes, n => n.Contains("sha256"));
        Assert.Contains(index.Notes, n => n.Contains("https"));
        Assert.Contains(index.Notes, n => n.Contains("more than once"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{ \"name\": \"no packs list\" }")]
    public async Task MalformedIndex_GivesClearError(string body)
    {
        _http.ServeText(IndexUrl, body);
        await Assert.ThrowsAsync<PackRepositoryException>(() => Client().FetchIndexAsync(IndexUrl));
    }

    // ---- HTTPS only ----

    [Theory]
    [InlineData("http://packs.example.test/repo/index.json")]
    [InlineData("ftp://packs.example.test/index.json")]
    [InlineData("file:///C:/index.json")]
    [InlineData("https://user:password@packs.example.test/index.json")]
    [InlineData("packs.example.test/index.json")]
    public async Task NonHttpsOrUnsafeUrls_AreRejected_WithoutAnyRequest(string url)
    {
        await Assert.ThrowsAsync<PackRepositoryException>(() => Client().FetchIndexAsync(url));
        var (viewModel, _, _) = await CreateViewModelAsync();
        await viewModel.AddRepositoryAsync(url);

        Assert.Empty(viewModel.Repositories);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task RedirectToHttp_IsRejected_AndNotFollowed()
    {
        _http.Redirect(IndexUrl, "http://packs.example.test/repo/index.json");
        _http.ServeText("http://packs.example.test/repo/index.json", IndexJson());

        var error = await Assert.ThrowsAsync<PackRepositoryException>(() => Client().FetchIndexAsync(IndexUrl));

        Assert.Contains("Refused a redirect", error.Message);
        Assert.Single(_http.Requests); // the http:// address was never requested
    }

    [Fact]
    public async Task PackDownloadRedirectToHttp_IsRejected_NothingInstalled()
    {
        var zip = await BuildValidPackAsync();
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.repo-pack", "packs/p.zip", Sha(zip))));
        _http.Redirect(Base + "packs/p.zip", "http://packs.example.test/repo/packs/p.zip", HttpStatusCode.MovedPermanently);
        _http.Serve("http://packs.example.test/repo/packs/p.zip", zip);
        var (viewModel, _, _) = await CreateViewModelAsync();

        await BrowseToAsync(viewModel, "ryn.repo-pack");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("Refused a redirect", viewModel.Message);
        Assert.False(PackInstalled("ryn.repo-pack"));
        Assert.DoesNotContain(_http.Requests, r => r.RequestUri!.Scheme == "http");
    }

    [Fact]
    public async Task HttpsToHttpsRedirect_IsFollowed_AndRelativeUrlsUseTheFinalAddress()
    {
        _http.Redirect(IndexUrl, "https://mirror.example.test/r/index.json", HttpStatusCode.TemporaryRedirect);
        _http.ServeText("https://mirror.example.test/r/index.json", IndexJson(Entry("ryn.alpha", "a.zip", new string('a', 64))));

        var index = await Client().FetchIndexAsync(IndexUrl);

        Assert.Equal("https://mirror.example.test/r/a.zip", Assert.Single(index.Packs).DownloadUri!.AbsoluteUri);
    }

    [Fact]
    public async Task RedirectLoop_IsStopped()
    {
        _http.Redirect(IndexUrl, IndexUrl);
        var error = await Assert.ThrowsAsync<PackRepositoryException>(() => Client().FetchIndexAsync(IndexUrl));
        Assert.Contains("Too many redirects", error.Message);
        Assert.Equal(PackRepositoryLimits.Default.MaxRedirects + 1, _http.Requests.Count);
    }

    [Fact]
    public void RealHandler_DoesNotAutoFollowRedirects_OrSendCookiesOrCredentials()
    {
        using var handler = PackRepositoryClient.CreateDefaultHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
    }

    // ---- Size limits ----

    [Fact]
    public async Task OversizedIndex_WithContentLength_IsRejectedBeforeDownloading()
    {
        var body = _http.ServeLarge(IndexUrl, 50L * 1024 * 1024, sendContentLength: true);
        var error = await Assert.ThrowsAsync<PackRepositoryException>(() => Client().FetchIndexAsync(IndexUrl));
        Assert.Contains("over the", error.Message);
        Assert.Equal(0, body.BytesRead);
    }

    [Fact]
    public async Task OversizedIndex_WithoutContentLength_StopsAtTheLimit()
    {
        var limits = PackRepositoryLimits.Default with { MaxIndexBytes = 64 * 1024 };
        var body = _http.ServeLarge(IndexUrl, 50L * 1024 * 1024, sendContentLength: false);
        await Assert.ThrowsAsync<PackRepositoryException>(() => Client(limits).FetchIndexAsync(IndexUrl));
        Assert.True(body.BytesRead <= 64 * 1024 + 16384, $"Read {body.BytesRead} bytes");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedPack_IsRejected_StopsEarly_NothingInstalled(bool sendContentLength)
    {
        var limits = PackRepositoryLimits.Default with { MaxPackBytes = 256 * 1024 };
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.huge", "huge.zip", new string('d', 64))));
        var body = _http.ServeLarge(Base + "huge.zip", 100L * 1024 * 1024, sendContentLength);
        var (viewModel, _, _) = await CreateViewModelAsync(limits: limits);

        await BrowseToAsync(viewModel, "ryn.huge");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("limit", viewModel.Message);
        Assert.False(PackInstalled("ryn.huge"));
        Assert.True(body.BytesRead <= 256 * 1024 + 81920, $"Read {body.BytesRead} bytes");
    }

    [Fact]
    public async Task PackDeclaredTooLargeInIndex_IsNotEvenRequested()
    {
        var limits = PackRepositoryLimits.Default with { MaxPackBytes = 1024 };
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.big", "big.zip", new string('d', 64), sizeBytes: 10_000)));
        var (viewModel, _, _) = await CreateViewModelAsync(limits: limits);

        await BrowseToAsync(viewModel, "ryn.big");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("limit", viewModel.Message);
        Assert.DoesNotContain(_http.Requests, r => r.RequestUri!.AbsoluteUri.EndsWith("big.zip", StringComparison.Ordinal));
    }

    // ---- Install ----

    [Fact]
    public async Task ValidPack_InstallsThroughTheNormalInstaller_AndShowsInCatalog()
    {
        var zip = await BuildValidPackAsync();
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.repo-pack", "packs/ryn.repo-pack-1.0.0.zip", Sha(zip), zip.Length)));
        _http.Serve(Base + "packs/ryn.repo-pack-1.0.0.zip", zip);
        var (viewModel, reloads, _) = await CreateViewModelAsync();

        await BrowseToAsync(viewModel, "ryn.repo-pack");
        await viewModel.InstallSelectedAsync();

        Assert.StartsWith("Installed Repo Pack 1.0.0", viewModel.Message);
        Assert.Single(reloads);
        var pack = (await new PackCatalogService(Packs).LoadAsync())["ryn.repo-pack"];
        Assert.True(pack.Verification.IsValid);
        Assert.Empty(LeftoverRepoTempFiles());
    }

    [Fact]
    public async Task HashMismatch_InstallsNothing_AndDeletesTheDownload()
    {
        var zip = await BuildValidPackAsync();
        var tampered = (byte[])zip.Clone();
        tampered[^10] ^= 0xFF;
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.repo-pack", "p.zip", Sha(zip))));
        _http.Serve(Base + "p.zip", tampered);
        var (viewModel, reloads, _) = await CreateViewModelAsync();

        await BrowseToAsync(viewModel, "ryn.repo-pack");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("doesn't match the SHA-256", viewModel.Message);
        Assert.False(PackInstalled("ryn.repo-pack"));
        Assert.Empty(reloads);
        Assert.Empty(LeftoverRepoTempFiles());
    }

    [Fact]
    public async Task FailedDownload_InstallsNothing_ClearMessage()
    {
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.gone", "gone.zip", new string('e', 64))));
        _http.Status(Base + "gone.zip", HttpStatusCode.NotFound);
        var (viewModel, _, _) = await CreateViewModelAsync();

        await BrowseToAsync(viewModel, "ryn.gone");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("404", viewModel.Message);
        Assert.False(PackInstalled("ryn.gone"));
    }

    [Fact]
    public async Task PackFailingManifestValidation_IsRejectedExactlyLikeALocalInstall()
    {
        // pack.json lists an unsafe path; the zip hash in index.json is correct, so only the installer can stop it.
        var zip = HandMadePack("ryn.unsafe", ("../outside.txt", "outside.txt", "hello"u8.ToArray()));
        var zipFile = Path.Combine(_root, "unsafe.zip");
        await File.WriteAllBytesAsync(zipFile, zip);
        var local = await Assert.ThrowsAsync<PackInstallException>(() => new PackInstallService(Path.Combine(_root, "localpacks")).InstallAsync(zipFile, false));

        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.unsafe", "unsafe.zip", Sha(zip))));
        _http.Serve(Base + "unsafe.zip", zip);
        var (viewModel, _, _) = await CreateViewModelAsync();
        await BrowseToAsync(viewModel, "ryn.unsafe");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("Unsafe manifest path", local.Message);
        Assert.Contains(local.Message, viewModel.Message);
        Assert.False(PackInstalled("ryn.unsafe"));
        Assert.Empty(LeftoverRepoTempFiles());
    }

    [Theory]
    [InlineData("tools/hack.exe", "MZ-or-not")]
    [InlineData("scripts/run.ps1", "Write-Host hi")]
    [InlineData("hook.dll", "data")]
    [InlineData("textures/innocent.png", "MZ\u0090\u0000program")]
    public async Task ExecutableInARepositoryPack_IsRejectedByTheInstaller_SameAsLocal(string path, string content)
    {
        var bytes = System.Text.Encoding.Latin1.GetBytes(content);
        var zip = HandMadePack("ryn.sneaky", ("readme.txt", "readme.txt", "hi"u8.ToArray()), (path, path, bytes));
        var zipFile = Path.Combine(_root, "sneaky.zip");
        await File.WriteAllBytesAsync(zipFile, zip);
        var local = await Assert.ThrowsAsync<PackInstallException>(() => new PackInstallService(Path.Combine(_root, "localpacks")).InstallAsync(zipFile, false));

        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.sneaky", "sneaky.zip", Sha(zip))));
        _http.Serve(Base + "sneaky.zip", zip);
        var (viewModel, _, _) = await CreateViewModelAsync();
        await BrowseToAsync(viewModel, "ryn.sneaky");
        await viewModel.InstallSelectedAsync();

        Assert.Contains("data-only", local.Message);
        Assert.Contains(local.Message, viewModel.Message);
        Assert.False(PackInstalled("ryn.sneaky"));
    }

    [Fact]
    public async Task AlreadyInstalled_AsksBeforeReplacing_AndKeepsItIfDeclined()
    {
        var v1 = await BuildValidPackAsync(version: "1.0.0");
        await File.WriteAllBytesAsync(Path.Combine(_root, "v1.zip"), v1);
        await new PackInstallService(Packs).InstallAsync(Path.Combine(_root, "v1.zip"), false);
        var v2 = await BuildValidPackAsync(version: "2.0.0");
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.repo-pack", "v2.zip", Sha(v2), version: "2.0.0")));
        _http.Serve(Base + "v2.zip", v2);
        var (viewModel, _, prompts) = await CreateViewModelAsync(confirmReplace: false);

        await BrowseToAsync(viewModel, "ryn.repo-pack");
        Assert.True(viewModel.SelectedPack!.IsInstalled);
        await viewModel.InstallSelectedAsync();

        Assert.Single(prompts);
        Assert.Contains("cancelled", viewModel.Message);
        Assert.Equal("1.0.0", (await new PackCatalogService(Packs).LoadAsync())["ryn.repo-pack"].Manifest.Version);
    }

    // ---- No background traffic, nothing personal sent ----

    [Fact]
    public async Task OpeningTheWindow_AndAddingARepository_MakeNoRequests()
    {
        await File.WriteAllTextAsync(SettingsPath.EnsureDirectory(), JsonSerializer.Serialize(new { packRepositories = new[] { IndexUrl } }));
        var (viewModel, _, _) = await CreateViewModelAsync();
        await viewModel.AddRepositoryAsync("https://other.example.test/index.json");

        Assert.Equal(2, viewModel.Repositories.Count);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Requests_AreOnlyUserTriggeredGets_WithNoCookiesOrAuthHeaders()
    {
        var zip = await BuildValidPackAsync();
        _http.ServeText(IndexUrl, IndexJson(Entry("ryn.repo-pack", "p.zip", Sha(zip))));
        _http.Serve(Base + "p.zip", zip);
        var (viewModel, _, _) = await CreateViewModelAsync();

        await BrowseToAsync(viewModel, "ryn.repo-pack");
        await viewModel.InstallSelectedAsync();

        Assert.Equal([IndexUrl, Base + "p.zip"], _http.Requests.Select(r => r.RequestUri!.AbsoluteUri));
        Assert.All(_http.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("RyreapModLoader/1.0", request.Headers.UserAgent.ToString());
        });
    }

    // ---- Settings ----

    [Fact]
    public async Task Repositories_AreSavedInSettings_WithoutOverwritingGamePaths()
    {
        var session = new AppSettingsSession(new AppSettingsStore(SettingsPath));
        var gamePaths = new GamePathsViewModel(session, new MockGameLocator(), new MockGameLauncher(), new MockGamePathPicker(), _ => { });
        await gamePaths.InitializeAsync();
        await gamePaths.SetGamePathAsync(@"C:\Games\Fake");
        var (viewModel, _, _) = await CreateViewModelAsync(session: session);

        await viewModel.AddRepositoryAsync(IndexUrl);
        await gamePaths.SetLauncherPathAsync(@"C:\Games\Fake\Launcher.exe");

        var saved = await new AppSettingsStore(SettingsPath).LoadAsync();
        Assert.Equal(@"C:\Games\Fake", saved.GamePath);
        Assert.Equal(@"C:\Games\Fake\Launcher.exe", saved.LauncherPath);
        Assert.Equal([IndexUrl], saved.PackRepositories);

        await viewModel.RemoveRepositoryAsync();
        Assert.Empty((await new AppSettingsStore(SettingsPath).LoadAsync()).PackRepositories);
    }

    [Fact]
    public async Task NoRepositoryByDefault()
    {
        var (viewModel, _, _) = await CreateViewModelAsync();
        Assert.Empty(viewModel.Repositories);
        Assert.Empty((await new AppSettingsStore(SettingsPath).LoadAsync()).PackRepositories);
    }
}

internal static class PathTestExtensions
{
    public static string EnsureDirectory(this string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        return filePath;
    }
}
