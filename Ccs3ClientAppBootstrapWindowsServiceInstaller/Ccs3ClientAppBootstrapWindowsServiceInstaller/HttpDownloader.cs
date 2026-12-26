using System;
using System.Collections.Generic;
using System.Net.Security;
using System.Text;
using System.Net.Http;
using System.Security.Cryptography;

namespace Ccs3ClientAppBootstrapWindowsServiceInstaller;

internal class HttpDownloader {

    public async Task Download(string url, string localFileToCreate) {

        var handler = new HttpClientHandler();

        handler.ServerCertificateCustomValidationCallback =
            (request, certificate, chain, sslPolicyErrors) => {
                return true;
            };
        using var client = new HttpClient(handler);

        byte[] fileContents = await client.GetByteArrayAsync(url);

        await File.WriteAllBytesAsync(
            localFileToCreate,
            fileContents);
    }

    public async Task DownloadWithProgress(string url, string localFileToCreate, IProgress<double> progress, CancellationToken cancellationToken) {
        var handler = new HttpClientHandler();

        handler.ServerCertificateCustomValidationCallback =
            (request, certificate, chain, sslPolicyErrors) => {
                return true;
            };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );

        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);

        await using var output = new FileStream(
            localFileToCreate,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true
        );

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int bytesRead;

        while ((bytesRead = await input.ReadAsync(
            buffer.AsMemory(0, buffer.Length),
            cancellationToken)) > 0) {
            await output.WriteAsync(
                buffer.AsMemory(0, bytesRead),
                cancellationToken);

            totalRead += bytesRead;

            if (totalBytes.HasValue && totalBytes.Value > 0) {
                double percentage = (double)totalRead / totalBytes.Value * 100;
                progress?.Report(percentage);
            }
        }

        progress?.Report(100);
    }
}
