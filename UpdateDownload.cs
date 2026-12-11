using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Nightframe;

internal static class UpdateDownload
{
    private const int BufferSize = 256 * 1024;
    private const int Attempts = 3;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(15);

    internal readonly record struct Progress(long Received, int Attempt, bool Verifying = false);

    internal static async Task DownloadAsync(HttpClient client, Uri uri, long size, string digest, string setup,
        Action<Progress> report, CancellationToken token)
    {
        var partial = setup + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(setup)!);
        using var downloadLock = new FileStream(setup + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        if (File.Exists(setup))
        {
            if (await VerifyAsync(setup, size, digest, report, token).ConfigureAwait(false)) return;
            File.Delete(setup);
        }

        try
        {
            await using (var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (file.Length > size) file.SetLength(0);
                for (var attempt = 1; file.Length < size; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    report(new Progress(file.Length, attempt));
                    try
                    {
                        await ReceiveAsync(client, uri, file, size, attempt, report, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && attempt < Attempts && IsTransient(ex))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), token).ConfigureAwait(false);
                    }
                }
                await file.FlushAsync(token).ConfigureAwait(false);
            }
            if (!await VerifyAsync(partial, size, digest, report, token).ConfigureAwait(false))
                throw new InvalidDataException("The downloaded Nightframe setup did not match the release checksum.");
            token.ThrowIfCancellationRequested();
            File.Move(partial, setup, overwrite: true);
        }
        catch (InvalidDataException)
        {
            File.Delete(partial);
            throw;
        }
    }

    private static async Task ReceiveAsync(HttpClient client, Uri uri, FileStream file, long size, int attempt,
        Action<Progress> report, CancellationToken token)
    {
        var offset = file.Length;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(StallLimit);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != offset || range.To != size - 1 || range.Length != size)
                throw new InvalidDataException("GitHub returned an unexpected byte range for the setup file.");
        }
        else if (response.StatusCode == HttpStatusCode.OK)
        {
            if (offset > 0)
            {
                file.SetLength(0);
                report(new Progress(0, attempt));
            }
            offset = 0;
        }
        else throw new InvalidDataException("GitHub returned an unexpected response for the setup file.");

        if (response.Content.Headers.ContentLength is { } length && length != size - offset)
            throw new InvalidDataException("The setup file size did not match the GitHub release.");

        file.Position = offset;
        using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        var buffer = new byte[BufferSize];
        var progress = Stopwatch.StartNew();
        while (file.Position < size)
        {
            idle.CancelAfter(StallLimit);
            var count = await input.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
            if (count == 0) break;
            if (count > size - file.Position)
                throw new InvalidDataException("GitHub returned more data than the release lists.");
            await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (progress.ElapsedMilliseconds < 180 && file.Position < size) continue;
            report(new Progress(file.Position, attempt));
            progress.Restart();
        }
        if (file.Position != size) throw new EndOfStreamException("The update download was interrupted.");
    }

    private static async Task<bool> VerifyAsync(string file, long size, string digest, Action<Progress> report,
        CancellationToken token)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != size) return false;
        report(new Progress(size, 1, Verifying: true));
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsTransient(Exception error) => error switch
    {
        HttpRequestException request => request.StatusCode is null or HttpStatusCode.RequestTimeout or
            HttpStatusCode.TooManyRequests || (int?)request.StatusCode >= 500,
        OperationCanceledException or EndOfStreamException or HttpIOException => true,
        _ => false
    };
}
