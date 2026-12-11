using System.Net;
using System.Net.Http;

namespace UniFiles;

internal static class UpdateClient
{
    private static readonly string BaseUrl = $"https://github.com/{UpdateManifest.Repository}/releases/";
    internal const string ManifestName = "UniFiles-update.json";
    internal const string SignatureName = "UniFiles-update.sig";
    internal sealed record Available(UpdateManifest Manifest, byte[] Bytes, byte[] Signature);

    internal static bool Allowed(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.Port == 443 &&
        uri.UserInfo.Length == 0 && (uri.IdnHost is "github.com" or "release-assets.githubusercontent.com" or
        "objects.githubusercontent.com" or "github-releases.githubusercontent.com");

    private static async Task Download(string url, Stream output, long limit, CancellationToken token, IProgress<(int, int)>? progress = null)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UniFiles-Updater/1.0");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var uri = new Uri(url);
        for (int redirects = 0; redirects < 8; redirects++)
        {
            if (!Allowed(uri)) throw new InvalidDataException("Endereço de atualização não permitido.");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location) throw new InvalidDataException("Redirecionamento inválido.");
                uri = new Uri(uri, location);
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Forbidden)
                throw new InvalidOperationException("Não há release pública disponível ou o acesso ao GitHub está bloqueado.");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Download excede o limite permitido.");
            using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[65536];
            long count = 0;
            int lastPercent = -1;
            int n;
            while ((n = await input.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false)) != 0)
            {
                if ((count += n) > limit) throw new InvalidDataException("Download excede o limite permitido.");
                await output.WriteAsync(buffer.AsMemory(0, n), timeout.Token).ConfigureAwait(false);
                int percent = (int)(count * 100 / limit);
                if (percent != lastPercent) { lastPercent = percent; progress?.Report(((int)count, (int)limit)); }
            }
            return;
        }
        throw new InvalidDataException("Excesso de redirecionamentos.");
    }

    internal static async Task<Available> Check(CancellationToken token)
    {
        var key = UpdateManifest.PublicKey(); // Fail closed before any network activity.
        using var manifest = new MemoryStream();
        using var signature = new MemoryStream();
        await Download(BaseUrl + "latest/download/" + ManifestName, manifest, UpdateManifest.MaxManifest, token).ConfigureAwait(false);
        await Download(BaseUrl + "latest/download/" + SignatureName, signature, 384, token).ConfigureAwait(false);
        var bytes = manifest.ToArray(); var sig = signature.ToArray();
        return new(UpdateManifest.Verify(bytes, sig, key), bytes, sig);
    }

    internal static async Task Stage(Available release, string stage, CancellationToken token, IProgress<(int, int)> progress)
    {
        File.WriteAllBytes(Path.Combine(stage, ManifestName), release.Bytes);
        File.WriteAllBytes(Path.Combine(stage, SignatureName), release.Signature);
        using var zip = new FileStream(Path.Combine(stage, UpdateManifest.Asset), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true);
        await Download(BaseUrl + $"download/v{release.Manifest.Version}/{UpdateManifest.Asset}", zip, release.Manifest.Length, token, progress).ConfigureAwait(false);
        zip.Position = 0;
        release.Manifest.VerifyPackage(zip);
    }
}
