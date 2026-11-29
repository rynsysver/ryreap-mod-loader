using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.PackBuilderTool;

public sealed record PackBuildOptions(
    string SourceFolder,
    string Id,
    string Name,
    string Version,
    string OutputFolder,
    string? Author = null,
    string GameBuild = PackBuilder.DefaultGameBuild,
    string? SettingsFile = null);

public sealed record PackBuildResult(string ManifestPath, string ZipPath, PackManifest Manifest, IReadOnlyList<string> Notes);

public sealed class PackBuildException(string message) : Exception(message);

/// <summary>
/// Builds a data-only pack: pack.json (with each file's path, size and SHA-256) plus &lt;id&gt;-&lt;version&gt;.zip.
/// The result is checked by installing it with the app's own PackInstallService into a throwaway folder;
/// if that fails, nothing is written to the output folder.
/// </summary>
public static class PackBuilder
{
    public const string DefaultGameBuild = "15313450";
    private static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);
    private static readonly DateTimeOffset FixedZipTimestamp = new(2024, 8, 10, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Packs must stay data-only: these types are refused.</summary>
    public static readonly IReadOnlySet<string> BlockedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".msi", ".msp", ".msix", ".appx", ".sys", ".drv", ".ocx",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js", ".jse", ".mjs", ".cjs", ".wsf", ".wsh",
        ".hta", ".jar", ".py", ".pyw", ".sh", ".lnk", ".url", ".reg", ".inf", ".scf", ".application", ".gadget",
        ".so", ".dylib", ".apk", ".class", ".wasm"
    };

    /// <summary>Test-only hook: lets a test damage the zip to prove the self-check blocks bad output. Always null in the tool.</summary>
    internal static Action<string>? AfterZipWrittenForTests;

    public static async Task<PackBuildResult> BuildAsync(PackBuildOptions options, CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        var source = Path.GetFullPath(options.SourceFolder);
        var output = Path.GetFullPath(options.OutputFolder);
        var notes = new List<string>();

        var files = CollectFiles(source, output, notes);
        if (files.Count == 0) throw new PackBuildException($"The source folder has no files to pack: {source}");

        var entries = new List<(string RelativePath, string FullPath, long Size, string Sha256)>();
        foreach (var (relativePath, fullPath) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (size, sha256) = await HashFileAsync(fullPath, relativePath, cancellationToken);
            entries.Add((relativePath, fullPath, size, sha256));
        }

        var (settings, keybinds) = options.SettingsFile is null ? ([], []) : LoadSettings(options.SettingsFile);
        var manifestBytes = WriteManifest(options, entries.Select(e => (e.RelativePath, e.Size, e.Sha256)).ToList(), settings, keybinds);

        // Build everything in a private work folder; only copy to the output folder after the installer accepts it.
        var work = Path.Combine(Path.GetTempPath(), $"ryreap-packbuild-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(work);
            var zipName = $"{options.Id}-{options.Version}.zip";
            var workManifest = Path.Combine(work, "pack.json");
            var workZip = Path.Combine(work, zipName);
            await File.WriteAllBytesAsync(workManifest, manifestBytes, cancellationToken);
            WriteZip(workZip, manifestBytes, entries.Select(e => (e.RelativePath, e.FullPath)).ToList());
            AfterZipWrittenForTests?.Invoke(workZip);

            var manifest = await SelfCheckAsync(workZip, work, cancellationToken);

            Directory.CreateDirectory(output);
            var manifestPath = Path.Combine(output, "pack.json");
            var zipPath = Path.Combine(output, zipName);
            File.Copy(workManifest, manifestPath, overwrite: true);
            File.Copy(workZip, zipPath, overwrite: true);
            return new PackBuildResult(manifestPath, zipPath, manifest, notes);
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>The installer's rule for a manifest path (relative, forward slashes, no "." or ".." parts, not rooted).</summary>
    public static bool IsAcceptablePackPath(string relativePath) =>
        PackInstallService.IsSafePackPath(relativePath) && !relativePath.Contains('\\') && !Path.IsPathRooted(relativePath);

    private static void ValidateOptions(PackBuildOptions options)
    {
        if (!PackInstallService.IsValidPackId(options.Id))
            throw new PackBuildException($"Invalid pack id '{options.Id}'. Use only letters, numbers, dots, underscores, and hyphens, and not only dots.");
        if (string.IsNullOrWhiteSpace(options.Name)) throw new PackBuildException("--name is required.");
        if (string.IsNullOrWhiteSpace(options.Version) || !VersionPattern.IsMatch(options.Version))
            throw new PackBuildException($"Invalid version '{options.Version}'. Use the form x.y.z, for example 1.0.0.");
        if (string.IsNullOrWhiteSpace(options.GameBuild)) throw new PackBuildException("--game-build cannot be empty.");
        if (string.IsNullOrWhiteSpace(options.SourceFolder)) throw new PackBuildException("A source folder is required.");
        var source = Path.GetFullPath(options.SourceFolder);
        if (!Directory.Exists(source)) throw new PackBuildException($"Source folder not found: {source}");
        if ((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new PackBuildException("The source folder itself is a symbolic link or junction. Use the real folder.");
    }

    /// <summary>All files to pack, sorted by path. Skips pack.json at the root, .zip files, hidden/system items, and the output folder.</summary>
    private static List<(string RelativePath, string FullPath)> CollectFiles(string source, string output, List<string> notes)
    {
        var result = new List<(string, string)>();
        var sourceRoot = source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Walk(new DirectoryInfo(source));
        result.Sort((a, b) => StringComparer.Ordinal.Compare(a.Item1, b.Item1));
        return result;

        void Walk(DirectoryInfo directory)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var fullPath = Path.GetFullPath(entry.FullName);
                if (!fullPath.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
                    throw new PackBuildException($"File is not under the source folder: {fullPath}");
                var relative = Path.GetRelativePath(source, fullPath).Replace('\\', '/');

                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new PackBuildException($"Symbolic links and junctions are not allowed in packs: {relative}");
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || entry.Name.StartsWith('.'))
                {
                    notes.Add($"Skipped hidden/system item: {relative}");
                    continue;
                }

                if (entry is DirectoryInfo subdirectory)
                {
                    if (IsSameOrInside(fullPath, output)) { notes.Add($"Skipped output folder: {relative}"); continue; }
                    Walk(subdirectory);
                    continue;
                }

                if (string.Equals(relative, "pack.json", StringComparison.OrdinalIgnoreCase)) { notes.Add("Skipped existing pack.json (it is regenerated)."); continue; }
                if (string.Equals(entry.Extension, ".zip", StringComparison.OrdinalIgnoreCase)) { notes.Add($"Skipped .zip file: {relative}"); continue; }
                if (string.Equals(entry.Name, "pack.json", StringComparison.OrdinalIgnoreCase))
                    throw new PackBuildException($"Only one pack.json is allowed; remove the nested one: {relative}");
                if (BlockedExtensions.Contains(entry.Extension))
                    throw new PackBuildException($"Packs are data-only; executable or script files are not allowed: {relative}");
                if (!IsAcceptablePackPath(relative))
                    throw new PackBuildException($"Unsafe path for a pack: {relative}");
                result.Add((relative, fullPath));
            }
        }
    }

    private static async Task<(long Size, string Sha256)> HashFileAsync(string fullPath, string relativePath, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var header = new byte[4];
            var read = await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, cancellationToken);
            if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
                throw new PackBuildException($"Packs are data-only; this file is a Windows program even though its name doesn't say so: {relativePath}");
            if (read >= 4 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
                throw new PackBuildException($"Packs are data-only; this file is a program: {relativePath}");
            stream.Position = 0;
            var hash = await SHA256.HashDataAsync(stream, cancellationToken);
            return (stream.Length, Convert.ToHexString(hash).ToLowerInvariant());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new PackBuildException($"Could not read {relativePath}: {exception.Message}");
        }
    }

    private static byte[] WriteManifest(PackBuildOptions options, IReadOnlyList<(string Path, long Size, string Sha256)> files, IReadOnlyList<JsonElement> settings, IReadOnlyList<JsonElement> keybinds)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", options.Id);
            writer.WriteString("name", options.Name.Trim());
            if (!string.IsNullOrWhiteSpace(options.Author)) writer.WriteString("author", options.Author.Trim());
            writer.WriteString("version", options.Version);
            writer.WriteString("gameBuild", options.GameBuild.Trim());
            writer.WriteStartArray("files");
            foreach (var file in files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", file.Path);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteNumber("sizeBytes", file.Size);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (settings.Count > 0) { writer.WriteStartArray("settings"); foreach (var s in settings) s.WriteTo(writer); writer.WriteEndArray(); }
            if (keybinds.Count > 0) { writer.WriteStartArray("keybinds"); foreach (var k in keybinds) k.WriteTo(writer); writer.WriteEndArray(); }
            writer.WriteEndObject();
        }
        // Always LF line endings so the same input gives the same bytes on any machine.
        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(buffer.ToArray()).Replace("\r\n", "\n") + "\n");
    }

    private static void WriteZip(string zipPath, byte[] manifestBytes, IReadOnlyList<(string RelativePath, string FullPath)> files)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry("pack.json", CompressionLevel.Optimal);
        manifestEntry.LastWriteTime = FixedZipTimestamp;
        using (var stream = manifestEntry.Open()) stream.Write(manifestBytes);
        foreach (var (relativePath, fullPath) in files)
        {
            // Timestamp must be set before the entry is opened for writing.
            var entry = archive.CreateEntry(relativePath, CompressionLevel.Optimal);
            entry.LastWriteTime = FixedZipTimestamp;
            using var input = File.OpenRead(fullPath);
            using var outputStream = entry.Open();
            input.CopyTo(outputStream);
        }
    }

    /// <summary>Installs the zip with the app's own installer into a throwaway folder. Any rejection aborts the build.</summary>
    private static async Task<PackManifest> SelfCheckAsync(string zipPath, string work, CancellationToken cancellationToken)
    {
        var scratchPacks = Path.Combine(work, "selfcheck-packs");
        try
        {
            var installed = await new PackInstallService(scratchPacks).InstallAsync(zipPath, replaceExisting: false, cancellationToken);
            return installed.Manifest;
        }
        catch (PackInstallException exception)
        {
            throw new PackBuildException($"Self-check failed; the Ryreap installer would reject this pack, so nothing was written. Reason: {exception.Message}");
        }
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var normalizedFolder = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var normalizedPath = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Optional settings ----

    private static readonly JsonSerializerOptions CatalogJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Reads {"settings": [...], "keybinds": [...]} and checks each entry with the same model and validator the app uses.
    /// The entries are copied into pack.json exactly as written.
    /// </summary>
    public static (List<JsonElement> Settings, List<JsonElement> Keybinds) LoadSettings(string settingsFile)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(File.ReadAllBytes(Path.GetFullPath(settingsFile))); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { throw new PackBuildException($"Could not read settings file: {exception.Message}"); }
        catch (JsonException exception) { throw new PackBuildException($"Settings file is not valid JSON: {exception.Message}"); }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new PackBuildException("Settings file must be a JSON object with \"settings\" and/or \"keybinds\" arrays.");
            var settings = ReadSection(document.RootElement, "settings", isKeybindSection: false);
            var keybinds = ReadSection(document.RootElement, "keybinds", isKeybindSection: true);
            var unknown = document.RootElement.EnumerateObject().Select(p => p.Name)
                .Where(name => !name.Equals("settings", StringComparison.OrdinalIgnoreCase) && !name.Equals("keybinds", StringComparison.OrdinalIgnoreCase)).ToList();
            if (unknown.Count > 0) throw new PackBuildException($"Settings file has unknown section(s): {string.Join(", ", unknown)}. Only \"settings\" and \"keybinds\" are allowed.");
            return (settings, keybinds);
        }
    }

    private static List<JsonElement> ReadSection(JsonElement root, string sectionName, bool isKeybindSection)
    {
        var property = root.EnumerateObject().FirstOrDefault(p => p.Name.Equals(sectionName, StringComparison.OrdinalIgnoreCase));
        if (property.Value.ValueKind == JsonValueKind.Undefined) return [];
        if (property.Value.ValueKind != JsonValueKind.Array) throw new PackBuildException($"\"{sectionName}\" must be an array.");

        var result = new List<JsonElement>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var element in property.Value.EnumerateArray())
        {
            index++;
            var where = $"{sectionName}[{index}]";
            if (element.ValueKind != JsonValueKind.Object) throw new PackBuildException($"{where} must be an object.");
            var hasKind = element.EnumerateObject().Any(p => p.Name.Equals("kind", StringComparison.OrdinalIgnoreCase));
            if (!isKeybindSection && !hasKind) throw new PackBuildException($"{where} needs a \"kind\" (toggle, text, number, choice, or keybind).");

            PackSettingDefinition definition;
            try { definition = element.Deserialize<PackSettingDefinition>(CatalogJsonOptions) ?? throw new PackBuildException($"{where} is empty."); }
            catch (JsonException exception) { throw new PackBuildException($"{where} is not a valid setting (check \"kind\" and value types): {exception.Message}"); }

            // The app treats every entry in "keybinds" as a keybind.
            if (isKeybindSection && definition.Kind != PackSettingKind.Keybind)
            {
                if (hasKind) throw new PackBuildException($"{where}: entries in \"keybinds\" must have kind \"keybind\" or no kind.");
                definition = new PackSettingDefinition { Id = definition.Id, Label = definition.Label, Kind = PackSettingKind.Keybind, Description = definition.Description, DefaultValue = definition.DefaultValue, DefaultText = definition.DefaultText };
            }

            ValidateSetting(definition, where);
            if (!ids.Add(definition.Id)) throw new PackBuildException($"{where}: id '{definition.Id}' is used more than once in \"{sectionName}\".");
            result.Add(element.Clone());
        }
        return result;
    }

    private static void ValidateSetting(PackSettingDefinition definition, string where)
    {
        if (string.IsNullOrWhiteSpace(definition.Id)) throw new PackBuildException($"{where} needs an \"id\".");
        if (definition.Kind == PackSettingKind.Number)
        {
            if (definition.Minimum is double min && definition.Maximum is double max && min > max)
                throw new PackBuildException($"{where}: minimum ({min}) is greater than maximum ({max}).");
            if (definition.Step is double step && step <= 0) throw new PackBuildException($"{where}: step must be greater than 0.");
        }
        if (definition.Kind == PackSettingKind.Choice)
        {
            if (definition.Options.Count == 0) throw new PackBuildException($"{where}: a choice setting needs at least one option.");
            if (definition.Options.Any(o => string.IsNullOrWhiteSpace(o.Value))) throw new PackBuildException($"{where}: every option needs a \"value\".");
            if (definition.Options.Select(o => o.Value).Distinct(StringComparer.Ordinal).Count() != definition.Options.Count)
                throw new PackBuildException($"{where}: option values must be unique.");
        }

        // Same check the app runs when it shows the setting: the default must be a valid value.
        var defaultValue = SettingValueValidator.GetDefault(definition);
        if (SettingValueValidator.Validate(definition, defaultValue) is string error)
            throw new PackBuildException($"{where}: default value '{defaultValue}' is not valid: {error}");
    }
}
