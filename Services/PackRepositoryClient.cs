using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ryreap.ModLoader.Services;

/// <summary>One pack listed in a repository's index.json.</summary>
public sealed class PackRepositoryEntry
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    /// <summary>Download location: an absolute https URL, or a path relative to index.json.</summary>
    public string Url { get; init; } = string.Empty;
    /// <summary>SHA-256 of the pack .zip itself.</summary>
    public string Sha256 { get; init; } = string.Empty;
    /// <summary>Optional size of the .zip in bytes, checked before downloading.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>The resolved https download URL (set when the index is read).</summary>
    [JsonIgnore] public Uri? DownloadUri { get; set; }
}

public sealed class PackRepositoryIndexFile
{
    public string? Name { get; init; }
    public List<PackRepositoryEntry>? Packs { get; init; }
}

/// <summary>A parsed index: the usable entries, plus notes about entries that were skipped and why.</summary>
public sealed record PackRepositoryIndex(Uri IndexUri, string? Name, IReadOnlyList<PackRepositoryEntry> Packs, IReadOnlyList<string> Notes);

public sealed class PackRepositoryException(string message) : Exception(message);

public sealed record PackRepositoryLimits(long MaxIndexBytes, long MaxPackBytes, int MaxEntries, int MaxRedirects)
{
    /// <summary>1 MB index, 256 MB pack, 1000 entries, 5 redirects.</summary>
    public static PackRepositoryLimits Default { get; } = new(1L * 1024 * 1024, 256L * 1024 * 1024, 1000, 5);
}

/// <summary>
/// Fetches pack repository indexes and pack zips. HTTPS only (including every redirect hop), size-capped,
/// no cookies, no credentials, and only when the user asks. Downloaded zips are just files: installing them
/// is done by <see cref="PackInstallService"/> after the zip's SHA-256 has been checked.
/// </summary>
public sealed class PackRepositoryClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient _http;
    private readonly PackRepositoryLimits _limits;

    public PackRepositoryClient(HttpMessageHandler? handler = null, PackRepositoryLimits? limits = null)
    {
        _limits = limits ?? PackRepositoryLimits.Default;
        _http = new HttpClient(handler ?? CreateDefaultHandler(), disposeHandler: true) { Timeout = TimeSpan.FromMinutes(5) };
        // A generic name only: nothing about the user, their account, or their machine.
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RyreapModLoader", "1.0"));
    }

    /// <summary>
    /// The real network handler: redirects are NOT followed automatically (each hop is checked for https here instead),
    /// and no cookies or credentials are ever sent.
    /// </summary>
    public static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(30)
    };

    /// <summary>Checks a URL is absolute https with a host and no user name/password in it. Returns the reason if not.</summary>
    public static string? CheckUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return "Enter a repository URL.";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed)) return "That isn't a valid web address.";
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return "Only https:// addresses are allowed.";
        if (string.IsNullOrEmpty(parsed.Host)) return "The address has no host name.";
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return "The address must not contain a user name or password.";
        uri = parsed;
        return null;
    }

    public async Task<PackRepositoryIndex> FetchIndexAsync(string indexUrl, CancellationToken cancellationToken = default)
    {
        if (CheckUrl(indexUrl, out var indexUri) is string problem) throw new PackRepositoryException(problem);
        using var response = await GetFollowingHttpsRedirectsAsync(indexUri!, cancellationToken);
        var finalUri = response.RequestMessage?.RequestUri ?? indexUri!;
        EnsureNotTooLarge(response, _limits.MaxIndexBytes, "index.json");
        var bytes = await ReadCappedAsync(response, _limits.MaxIndexBytes, "index.json", cancellationToken);

        PackRepositoryIndexFile? file;
        try { file = JsonSerializer.Deserialize<PackRepositoryIndexFile>(bytes, JsonOptions); }
        catch (JsonException exception) { throw new PackRepositoryException($"index.json is not valid: {exception.Message}"); }
        if (file?.Packs is null) throw new PackRepositoryException("index.json must be an object with a \"packs\" list.");
        if (file.Packs.Count > _limits.MaxEntries) throw new PackRepositoryException($"index.json lists {file.Packs.Count} packs; the limit is {_limits.MaxEntries}.");

        var notes = new List<string>();
        var packs = new List<PackRepositoryEntry>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var entry in file.Packs)
        {
            position++;
            if (entry is null) { notes.Add($"Entry {position}: empty, skipped."); continue; }
            var label = string.IsNullOrWhiteSpace(entry.Id) ? $"Entry {position}" : $"'{entry.Id}'";
            var reason = CheckEntry(entry, finalUri, out var downloadUri);
            if (reason is not null) { notes.Add($"{label}: {reason} Skipped."); continue; }
            if (!ids.Add(entry.Id)) { notes.Add($"{label}: listed more than once; only the first is shown."); continue; }
            entry.DownloadUri = downloadUri;
            packs.Add(entry);
        }
        return new PackRepositoryIndex(finalUri, string.IsNullOrWhiteSpace(file.Name) ? null : file.Name.Trim(), packs, notes);
    }

    /// <summary>
    /// Downloads an entry's zip to <paramref name="destinationFile"/>, hashing it while it streams. If the SHA-256 doesn't
    /// match index.json (or anything else fails), the file is deleted and an error is thrown.
    /// </summary>
    public async Task DownloadPackAsync(PackRepositoryEntry entry, string destinationFile, CancellationToken cancellationToken = default)
    {
        if (entry.DownloadUri is null) throw new PackRepositoryException("This pack has no valid download address.");
        if (entry.SizeBytes is long declared && declared > _limits.MaxPackBytes)
            throw new PackRepositoryException($"The pack is {FormatBytes(declared)}, over the {FormatBytes(_limits.MaxPackBytes)} limit.");

        try
        {
            using var response = await GetFollowingHttpsRedirectsAsync(entry.DownloadUri, cancellationToken);
            EnsureNotTooLarge(response, _limits.MaxPackBytes, "pack");
            if (entry.SizeBytes is long expected && response.Content.Headers.ContentLength is long actual && actual != expected)
                throw new PackRepositoryException($"The server says the pack is {actual} bytes, but index.json says {expected}.");

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(destinationFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > _limits.MaxPackBytes) throw new PackRepositoryException($"The pack is over the {FormatBytes(_limits.MaxPackBytes)} limit; download stopped.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            var actualHash = Convert.ToHexString(sha.GetHashAndReset());
            if (!string.Equals(actualHash, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new PackRepositoryException("The downloaded pack doesn't match the SHA-256 in index.json. It may have been changed or damaged, so it was not installed.");
        }
        catch
        {
            try { File.Delete(destinationFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Dispose() => _http.Dispose();

    private static string? CheckEntry(PackRepositoryEntry entry, Uri indexUri, out Uri? downloadUri)
    {
        downloadUri = null;
        if (!PackInstallService.IsValidPackId(entry.Id)) return "invalid or missing id.";
        if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Version)) return "name and version are required.";
        var hash = entry.Sha256?.Trim() ?? string.Empty;
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) return "sha256 must be 64 hexadecimal characters.";
        if (entry.SizeBytes is long size && size <= 0) return "sizeBytes must be greater than 0.";
        if (string.IsNullOrWhiteSpace(entry.Url)) return "url is required.";
        if (!Uri.TryCreate(indexUri, entry.Url.Trim(), out var resolved)) return "url is not a valid address.";
        if (CheckUrl(resolved.AbsoluteUri, out downloadUri) is string problem) return $"url: {problem}";
        return null;
    }

    private async Task<HttpResponseMessage> GetFollowingHttpsRedirectsAsync(Uri uri, CancellationToken cancellationToken)
    {
        var current = uri;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
            catch (HttpRequestException exception) { throw new PackRepositoryException($"Could not connect: {exception.Message}"); }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new PackRepositoryException("The server took too long to respond."); }

            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new PackRepositoryException("The server sent a redirect with no address.");
                if (hop >= _limits.MaxRedirects) throw new PackRepositoryException("Too many redirects.");
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (CheckUrl(next.AbsoluteUri, out var checkedNext) is string problem)
                    throw new PackRepositoryException($"Refused a redirect to {next.Scheme}://{next.Host}: {problem}");
                current = checkedNext!;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var reason = $"The server answered {status} {response.ReasonPhrase}.";
                response.Dispose();
                throw new PackRepositoryException(reason);
            }
            response.RequestMessage ??= new HttpRequestMessage(HttpMethod.Get, current);
            response.RequestMessage.RequestUri = current;
            return response;
        }
    }

    private static void EnsureNotTooLarge(HttpResponseMessage response, long limit, string what)
    {
        if (response.Content.Headers.ContentLength is long length && length > limit)
            throw new PackRepositoryException($"The {what} is {FormatBytes(length)}, over the {FormatBytes(limit)} limit. Nothing was downloaded.");
    }

    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, long limit, string what, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit) throw new PackRepositoryException($"The {what} is over the {FormatBytes(limit)} limit; download stopped.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.#} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} bytes";
}

/// <summary>
/// Install from a repository: download the zip to a temp file, check its SHA-256 against index.json, and only then hand it
/// to the same <see cref="PackInstallService"/> every local install uses. The temp file is always deleted.
/// </summary>
public sealed class PackRepositoryInstaller(PackRepositoryClient client, PackInstallService installer, string? tempDirectory = null)
{
    /// <summary>Where downloads are kept until installed (default: the system temp folder).</summary>
    public string TempDirectory { get; } = tempDirectory ?? Path.GetTempPath();

    public async Task<PackInstallResult> InstallAsync(PackRepositoryEntry entry, bool replaceExisting, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(TempDirectory);
        var tempZip = Path.Combine(TempDirectory, $"ryreap-repo-{Guid.NewGuid():N}.zip");
        try
        {
            await client.DownloadPackAsync(entry, tempZip, cancellationToken); // throws (and deletes) on hash mismatch
            return await installer.InstallAsync(tempZip, replaceExisting, cancellationToken);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
