#nullable enable

using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SynToolkit.Services.SynToolkitUpdate
{
    public enum UpdateInstallStage
    {
        Downloading,
        Verifying,
        Starting
    }

    public sealed record UpdateInstallProgress(
        UpdateInstallStage Stage,
        long BytesReceived = 0,
        long? TotalBytes = null);

    public enum UpdateInstallOutcome
    {
        Started,
        Canceled,
        Failed
    }

    /// <summary>
    /// Downloads a release asset and verifies it. Never runs the file.
    /// </summary>
    public static class UpdatePackageDownloader
    {
        private const int BufferSize = 81920;
        private const long ReportEveryBytes = 512 * 1024;

        public static async Task DownloadAsync(
            HttpClient client,
            string url,
            long? expectedSize,
            string? expectedDigest,
            string destinationPath,
            IProgress<UpdateInstallProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            using (HttpResponseMessage response = await client.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();

                // Redirects are followed automatically, so check where the bytes
                // actually came from before writing them to disk.
                if (!IsTrustedDownloadUrl(response.RequestMessage?.RequestUri?.AbsoluteUri))
                {
                    throw new InvalidOperationException("The update download came from an untrusted host.");
                }

                long? total = expectedSize ?? response.Content.Headers.ContentLength;
                progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Downloading, 0, total));

                await using Stream source = await response.Content
                    .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using FileStream destination = new(
                    destinationPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                byte[] buffer = new byte[BufferSize];
                long received = 0;
                long lastReported = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (received - lastReported >= ReportEveryBytes)
                    {
                        lastReported = received;
                        progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Downloading, received, total));
                    }
                }
            }

            progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Verifying));

            long downloadedSize = new FileInfo(destinationPath).Length;
            if (downloadedSize == 0 || (expectedSize is long size && downloadedSize != size))
            {
                throw new InvalidOperationException(
                    $"The update download is incomplete ({downloadedSize} of {expectedSize?.ToString() ?? "unknown"} bytes).");
            }

            if (string.IsNullOrWhiteSpace(expectedDigest))
            {
                // Older releases publish no digest; only the size above was checked.
                App.logger.Warn("[Update] The release publishes no SHA-256 digest; only the download size was verified.");
                return;
            }

            await using FileStream downloaded = File.OpenRead(destinationPath);
            byte[] hash = await SHA256.HashDataAsync(downloaded, cancellationToken).ConfigureAwait(false);
            if (!DigestMatches(expectedDigest, Convert.ToHexString(hash)))
            {
                throw new InvalidOperationException("The update download failed its SHA-256 integrity check.");
            }
        }

        public static bool IsTrustedDownloadUrl(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        private static bool DigestMatches(string expectedDigest, string actualHexDigest)
        {
            const string sha256Prefix = "sha256:";
            string expected = expectedDigest.Trim();
            if (!expected.StartsWith(sha256Prefix, StringComparison.OrdinalIgnoreCase))
            {
                // GitHub only publishes sha256 digests today; anything else can't be checked.
                App.logger.Warn($"[Update] Ignoring unsupported digest algorithm: {expectedDigest}");
                return true;
            }

            return string.Equals(
                expected[sha256Prefix.Length..].Trim(),
                actualHexDigest,
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
