using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Nightframe;

internal static class NightframeCache
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nightframe", "cache-v1");
    private static readonly string RefreshStamp = Path.Combine(Folder, ".last-refresh");
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan ArtworkLifetime = TimeSpan.FromDays(30);
    private static readonly object DiskGate = new();
    private static readonly ConcurrentDictionary<(int Epoch, string Name, bool Refresh), Lazy<Task<byte[]>>> Requests = new();
    private static readonly HttpClient ArtworkClient = new() { Timeout = TimeSpan.FromSeconds(16) };
    private static readonly SemaphoreSlim ArtworkSlots = new(6);
    private static int epoch;
    private static int writes;

    public static int Epoch => Volatile.Read(ref epoch);

    public static Task<byte[]> MetadataAsync(string path, Func<Task<byte[]>> fetch, CancellationToken cancellation, bool refresh = false) =>
        GetAsync("data:" + path, TimeSpan.FromHours(path.StartsWith("search/", StringComparison.Ordinal) ? 6 : 12), fetch, cancellation, refresh);

    private static string PathFor(string key) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".cache");

    public static async Task<byte[]?> ReadPageAsync(string key, CancellationToken cancellation)
    {
        try { return await File.ReadAllBytesAsync(PathFor("page:" + key), cancellation); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static Task SavePageAsync(string key, byte[] bytes, int version) =>
        Task.Run(() => Store(version, PathFor("page:" + key), bytes));

    public static Task<byte[]> ArtworkAsync(string uri) =>
        GetAsync("art:" + uri, ArtworkLifetime, async () =>
        {
            await ArtworkSlots.WaitAsync().ConfigureAwait(false);
            try { return await ArtworkClient.GetByteArrayAsync(uri).ConfigureAwait(false); }
            finally { ArtworkSlots.Release(); }
        }, CancellationToken.None);

    public static async Task PreloadArtworkAsync(string uri, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var file = new FileInfo(PathFor("art:" + uri));
        if (file.Exists && file.Length > 0 && DateTime.UtcNow - file.LastWriteTimeUtc <= ArtworkLifetime) return;
        await ArtworkAsync(uri).WaitAsync(cancellation).ConfigureAwait(false);
    }

    private static Task<byte[]> GetAsync(string key, TimeSpan lifetime, Func<Task<byte[]>> fetch,
        CancellationToken cancellation, bool refresh = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var id = (Epoch, hash, refresh);
        var job = Requests.GetOrAdd(id, item => new Lazy<Task<byte[]>>(() => ReadOrFetchAsync(item, lifetime, fetch)));
        return job.Value.WaitAsync(cancellation);
    }

    private static async Task<byte[]> ReadOrFetchAsync((int Epoch, string Name, bool Refresh) id, TimeSpan lifetime, Func<Task<byte[]>> fetch)
    {
        var path = Path.Combine(Folder, id.Name + ".cache");
        try
        {
            byte[]? cached = null;
            if (!id.Refresh && id.Epoch == Epoch && File.Exists(path))
            {
                try
                {
                    cached = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                    if (id.Epoch == Epoch && cached.Length > 0 &&
                        DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= lifetime) return cached;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            byte[] bytes;
            try { bytes = await fetch().ConfigureAwait(false); }
            catch (HttpRequestException ex) when (id.Epoch == Epoch && cached is { Length: > 0 } &&
                (ex.StatusCode is null or System.Net.HttpStatusCode.TooManyRequests || (int?)ex.StatusCode >= 500))
            { return cached; }
            catch (TaskCanceledException) when (id.Epoch == Epoch && cached is { Length: > 0 })
            { return cached; }
            if (bytes.Length is > 0 and <= 10_000_000)
                await Task.Run(() => Store(id.Epoch, path, bytes)).ConfigureAwait(false);
            return bytes;
        }
        finally { Requests.TryRemove(id, out _); }
    }

    private static void Store(int version, string path, byte[] bytes)
    {
        lock (DiskGate)
        {
            if (version != Epoch) return;
            try
            {
                Directory.CreateDirectory(Folder);
                var partial = path + ".tmp";
                File.WriteAllBytes(partial, bytes);
                File.Move(partial, path, true);
                if (++writes % 24 == 0)
                {
                    long total = 0;
                    var entries = new DirectoryInfo(Folder).EnumerateFiles("*.cache")
                        .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
                    foreach (var file in entries)
                    {
                        total += file.Length;
                        if (total > 240L * 1024 * 1024) file.Delete();
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static Task ReloadAsync() => Task.Run(() =>
    {
        lock (DiskGate) Reload(DateTime.UtcNow);
    });

    public static Task<bool> RefreshDueAsync() => Task.Run(() =>
    {
        lock (DiskGate)
        {
            var now = DateTime.UtcNow;
            var previous = File.GetLastWriteTimeUtc(RefreshStamp);
            if (previous <= now && now - previous < RefreshInterval) return false;
            // Keep durable artwork and the last usable catalog snapshot while content is refreshed.
            WriteStamp(now);
            return true;
        }
    });

    private static void Reload(DateTime refreshedAt)
    {
        Directory.CreateDirectory(Folder);
        Interlocked.Increment(ref epoch);
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            var name = Path.GetFileName(file);
            if (name.Length is 70 or 74 && name.AsSpan(0, 64).IndexOfAnyExcept("0123456789ABCDEF") < 0 &&
                (name.EndsWith(".cache", StringComparison.Ordinal) || name.EndsWith(".cache.tmp", StringComparison.Ordinal)))
                File.Delete(file);
        }
        WriteStamp(refreshedAt);
    }

    private static void WriteStamp(DateTime refreshedAt)
    {
        Directory.CreateDirectory(Folder);
        using (File.Open(RefreshStamp, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)) { }
        File.SetLastWriteTimeUtc(RefreshStamp, refreshedAt);
    }
}
