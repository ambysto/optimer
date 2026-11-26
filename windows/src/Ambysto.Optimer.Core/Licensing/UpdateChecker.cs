using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ambysto.Optimer.Core.Licensing;

public enum UpdateState
{
    Current,
    Available,
    Failed
}

public sealed record UpdateResult(UpdateState State, Version? Version, Uri? DownloadPage);

public sealed class UpdateChecker : IDisposable
{
    private static readonly UpdateResult Failure = new(UpdateState.Failed, null, null);
    private static readonly string[] DisallowedExtensions = [".msi", ".exe", ".msix", ".msixbundle", ".zip"];

    private readonly HttpClient _client;

    public static Uri FeedUri { get; } = new("https://optimer.ambysto.com/windows/latest.json");
    public const int MaxManifestBytes = 16384;
    public static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(10);

    public UpdateChecker()
        : this(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            PreAuthenticate = false,
            Credentials = null,
        })
    {
    }

    public UpdateChecker(HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<UpdateResult> CheckAsync(Version installedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);
        cancellationToken.ThrowIfCancellationRequested();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FeedUri);
            request.Headers.Accept.ParseAdd("application/json");

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxManifestBytes)
            {
                return Failure;
            }

            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var bytes = new byte[MaxManifestBytes + 1];
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await body.ReadAsync(bytes.AsMemory(length), deadline.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            deadline.Token.ThrowIfCancellationRequested();
            if (length > MaxManifestBytes)
            {
                return Failure;
            }

            var json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes, 0, length);
            return Parse(json, installedVersion);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or DecoderFallbackException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Failure;
        }
    }

    private static UpdateResult Parse(string json, Version installed)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return Failure;
        }

        string? versionText = null;
        string? pageText = null;
        var versionSeen = false;
        var pageSeen = false;

        foreach (var field in document.RootElement.EnumerateObject())
        {
            if (field.NameEquals("version"))
            {
                if (versionSeen || field.Value.ValueKind != JsonValueKind.String)
                {
                    return Failure;
                }

                versionSeen = true;
                versionText = field.Value.GetString();
            }
            else if (field.NameEquals("downloadUrl"))
            {
                if (pageSeen || field.Value.ValueKind != JsonValueKind.String)
                {
                    return Failure;
                }

                pageSeen = true;
                pageText = field.Value.GetString();
            }
        }

        var parts = versionText?.Split('.');
        if (parts is not { Length: 3 }
            || !ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !ushort.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var build)
            || !TryValidateLandingPage(pageText, out var page))
        {
            return Failure;
        }

        var version = new Version(major, minor, build);
        var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
        return version > current
            ? new UpdateResult(UpdateState.Available, version, page)
            : new UpdateResult(UpdateState.Current, version, null);
    }

    internal static bool TryValidateLandingPage(string? text, out Uri? page)
    {
        page = null;
        if (string.IsNullOrWhiteSpace(text) || !string.Equals(text, text.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        var decoded = Uri.UnescapeDataString(text);
        foreach (var c in decoded)
        {
            if (char.IsControl(c) || c == '\\')
            {
                return false;
            }
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !uri.IsDefaultPort)
        {
            return false;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
        foreach (var extension in DisallowedExtensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        page = uri;
        return true;
    }

    public void Dispose() => _client.Dispose();
}
