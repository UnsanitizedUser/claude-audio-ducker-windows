using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Sigstore;

namespace ClaudeAudioDucker;

/// <summary>
/// Installs a newer release only if its setup carries the build provenance that
/// "gh attestation verify" checks: built by this repository's release workflow from the release tag.
/// </summary>
internal static class Updater
{
    private const string Repository = "UnsanitizedUser/claude-audio-ducker-windows";
    private const string SetupName = "ClaudeAudioDuckerSetup.exe";
    private const string WorkPrefix = "ClaudeAudioDuckerUpdate-";

    public static Version Current { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } version ? new(version.Major, version.Minor, version.Build) : new();

    public static string ProjectPage => $"https://github.com/{Repository}";

    /// <summary>When GitHub published this version, or null if there is no release for it.</summary>
    public static async Task<DateTimeOffset?> PublishedAsync()
    {
        using var client = CreateClient();
        client.Timeout = TimeSpan.FromSeconds(5);
        using var response = await client.GetAsync($"https://api.github.com/repos/{Repository}/releases/tags/v{Current}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<JsonElement>();
        return release.GetProperty("published_at").GetDateTimeOffset();
    }

    public static string ReleasePage(string tag) => $"https://github.com/{Repository}/releases/tag/{tag}";

    /// <summary>The tag of the latest release if it is newer than this app, otherwise null.</summary>
    public static async Task<string?> FindNewerAsync()
    {
        using var client = CreateClient();
        var release = await client.GetFromJsonAsync<JsonElement>($"https://api.github.com/repos/{Repository}/releases/latest");
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        // Only plain vX.Y.Z tags; a downgrade is never offered.
        return tag.StartsWith('v') && Version.TryParse(tag[1..], out var latest) && latest.Build >= 0 &&
            latest.Revision < 0 && latest > Current ? tag : null;
    }

    /// <summary>Downloads the setup of a release, verifies it and starts it. The app must exit afterwards.</summary>
    public static async Task InstallAsync(string tag)
    {
        RemoveOldDownloads();
        var work = Directory.CreateTempSubdirectory(WorkPrefix);
        string path = Path.Combine(work.FullName, SetupName);
        using var client = CreateClient();
        await using (var source = await client.GetStreamAsync($"https://github.com/{Repository}/releases/download/{tag}/{SetupName}"))
        await using (var target = new FileStream(path, FileMode.CreateNew))
            await source.CopyToAsync(target);

        // Held open until the setup runs, so the verified file cannot be replaced in between.
        using var setup = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] digest = await SHA256.HashDataAsync(setup);

        using var response = await client.GetAsync(
            $"https://api.github.com/repos/{Repository}/attestations/sha256:{Convert.ToHexStringLower(digest)}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidDataException("GitHub has no build provenance for this download.");
        response.EnsureSuccessStatusCode();
        await VerifyAsync(await response.Content.ReadFromJsonAsync<JsonElement>(), digest, tag);

        using var process = Process.Start(new ProcessStartInfo(path, "--update") { UseShellExecute = false })!;
        // A working setup waits for this app to exit. If it is already gone, keep the app running and say so.
        var exited = process.WaitForExitAsync();
        if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(3))) == exited)
            throw new InvalidOperationException($"The setup stopped right away (exit code {process.ExitCode}).");
    }

    /// <summary>Throws unless one of GitHub's attestations proves where the file with this digest was built.</summary>
    internal static async Task VerifyAsync(JsonElement response, byte[] digest, string tag)
    {
        var identity = CertificateIdentity.ForGitHubActions("UnsanitizedUser", "claude-audio-ducker-windows");
        identity.SubjectAlternativeNamePattern = null;
        identity.SubjectAlternativeName =
            $"https://github.com/{Repository}/.github/workflows/release.yml@refs/tags/{tag}";
        identity.Extensions = new CertificateExtensionPolicy
        {
            SourceRepositoryUri = $"https://github.com/{Repository}",
            SourceRepositoryRef = $"refs/tags/{tag}",
            RunnerEnvironment = "github-hosted"
        };
        var policy = new VerificationPolicy { CertificateIdentity = identity };
        var verifier = new SigstoreVerifier();

        string hex = Convert.ToHexStringLower(digest);
        Exception? failure = null;
        foreach (var attestation in response.GetProperty("attestations").EnumerateArray())
        {
            try
            {
                var bundle = SigstoreBundle.Deserialize(attestation.GetProperty("bundle").GetRawText());
                var result = await verifier.VerifyDigestAsync(digest, HashAlgorithmType.Sha256, bundle, policy);
                // VerifyDigestAsync does not compare the digest with the signed statement, so this does.
                if (result.Statement is { PredicateType: "https://slsa.dev/provenance/v1" } statement &&
                    statement.Subject.Any(subject => subject.Digest.TryGetValue("sha256", out var signed) && signed == hex))
                    return;
            }
            catch (VerificationException error) { failure = error; }
        }

        throw new InvalidDataException("The download could not be verified and was not started. " + failure?.Message, failure);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ClaudeAudioDucker");
        return client;
    }

    private static void RemoveOldDownloads()
    {
        foreach (var directory in Directory.EnumerateDirectories(Path.GetTempPath(), WorkPrefix + "*"))
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
