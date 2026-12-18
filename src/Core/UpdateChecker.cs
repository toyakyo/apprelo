using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AppRelo.Core;

public enum UpdateStatus { Newer, UpToDate, NoRelease, Failed }

/// <summary>A published release.</summary>
internal sealed record ReleaseInfo(string Version, string Tag, string PageUrl, string Notes, DateTimeOffset? Published);

internal sealed record UpdateResult(UpdateStatus Status, ReleaseInfo? Release, string Error = "");

/// <summary>
/// Looks up the newest published release on GitHub. One anonymous request to the public releases API; nothing about the user or the
/// machine is sent. It only reports; nothing is downloaded or installed.
/// </summary>
internal sealed class UpdateChecker(HttpMessageHandler? handler = null)
{
    public const string Owner = "toyakyo", Repo = "apprelo";
    public static string LatestUrl => $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
    public static string ReleasesPage => $"https://github.com/{Owner}/{Repo}/releases";

    public async Task<UpdateResult> CheckAsync(string currentVersion, CancellationToken token)
    {
        try
        {
            using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            http.Timeout = TimeSpan.FromSeconds(10);
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AppRelo", currentVersion));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return new UpdateResult(UpdateStatus.NoRelease, null);
            if (!response.IsSuccessStatusCode)
                return new UpdateResult(UpdateStatus.Failed, null, Loc.F("GitHub 回應了錯誤（{0}）。", (int)response.StatusCode));
            return Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), currentVersion);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new UpdateResult(UpdateStatus.Failed, null, ex is TaskCanceledException ? Loc.T("連線逾時。") : ex.Message);
        }
    }

    /// <summary>Reads the releases/latest JSON and compares its version with the running one.</summary>
    internal static UpdateResult Parse(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return new UpdateResult(UpdateStatus.NoRelease, null);
            if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return new UpdateResult(UpdateStatus.NoRelease, null);
            var version = ParseVersion(tag);
            if (version is null) return new UpdateResult(UpdateStatus.Failed, null, Loc.F("無法辨識版本標籤「{0}」。", tag));

            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            DateTimeOffset? published = root.TryGetProperty("published_at", out var pa) && pa.TryGetDateTimeOffset(out var when) ? when : null;
            var release = new ReleaseInfo(version.ToString(3), tag, IsTrustedPage(url) ? url : ReleasesPage, notes.Trim(), published);

            var current = ParseVersion(currentVersion);
            return new UpdateResult(current is not null && version > current ? UpdateStatus.Newer : UpdateStatus.UpToDate, release);
        }
        catch (JsonException ex) { return new UpdateResult(UpdateStatus.Failed, null, ex.Message); }
    }

    /// <summary>"v1.2.3", "1.2" or "1.2.3-beta" → 1.2.3 (missing parts are 0); null when there is no number.</summary>
    internal static Version? ParseVersion(string text)
    {
        text = text.Trim().TrimStart('v', 'V');
        int end = 0;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.')) end++;
        var parts = text[..end].Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 4) return null;
        var numbers = new int[3];
        for (int i = 0; i < Math.Min(parts.Length, 3); i++)
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>Only this project's own release pages are ever opened from a server answer.</summary>
    internal static bool IsTrustedPage(string url)
        => url.StartsWith($"https://github.com/{Owner}/{Repo}/", StringComparison.OrdinalIgnoreCase);
}
