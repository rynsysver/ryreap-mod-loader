namespace Ryreap.ModLoader.Models;

public sealed record FileVerificationResult(string RelativePath, bool IsValid, string? Error = null);

public sealed record PackVerificationResult(IReadOnlyList<FileVerificationResult> Files)
{
    public bool IsValid => Files.All(file => file.IsValid);
}
