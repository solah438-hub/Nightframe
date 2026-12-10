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
    private static readonly object DiskGate = new();
    private static readonly ConcurrentDictionary<(int Epoch, string Name), Lazy<Task<byte[]>>> Requests = new();
    private static readonly HttpClient ArtworkClient = new() { Timeout = TimeSpan.FromSeconds(16) };
    private static readonly SemaphoreSlim ArtworkSlots = new(6);
    private static int epoch;
    private static int writes;

    public static int Epoch => Volatile.Read(ref epoch);

    public static Task<byte[]> MetadataAsync(string path, Func<Task<byte[]>> fetch, CancellationToken cancellation) =>
        GetAsync("data:" + path, TimeSpan.FromHours(path.StartsWith("search/", StringComparison.Ordinal) ? 6 : 12), fetch, cancellation);

    public static Task<byte[]> ArtworkAsync(string uri) =>
        GetAsync("art:" + uri, TimeSpan.FromDays(30), async () =>
        {
            await ArtworkSlots.WaitAsync();
            try { return await ArtworkClient.GetByteArrayAsync(uri); }
            finally { ArtworkSlots.Release(); }
        }, CancellationToken.None);

    private static Task<byte[]> GetAsync(string key, TimeSpan lifetime, Func<Task<byte[]>> fetch,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var id = (Epoch, hash);
        var job = Requests.GetOrAdd(id, item => new Lazy<Task<byte[]>>(() => ReadOrFetchAsync(item, lifetime, fetch)));
        return job.Value.WaitAsync(cancellation);
    }

    private static async Task<byte[]> ReadOrFetchAsync((int Epoch, string Name) id, TimeSpan lifetime, Func<Task<byte[]>> fetch)
    {
        var path = Path.Combine(Folder, id.Name + ".cache");
        try
        {
            if (id.Epoch == Epoch && File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= lifetime)
            {
                try
                {
                    var cached = await File.ReadAllBytesAsync(path);
                    if (id.Epoch == Epoch && cached.Length > 0) return cached;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var bytes = await fetch();
            if (bytes.Length is > 0 and <= 10_000_000)
                await Task.Run(() => Store(id.Epoch, path, bytes));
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

    public static Task<bool> ReloadIfDueAsync() => Task.Run(() =>
    {
        lock (DiskGate)
        {
            var now = DateTime.UtcNow;
            var previous = File.GetLastWriteTimeUtc(RefreshStamp);
            if (previous <= now && now - previous < RefreshInterval) return false;
            Reload(now);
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
        using (File.Open(RefreshStamp, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)) { }
        File.SetLastWriteTimeUtc(RefreshStamp, refreshedAt);
    }
}
