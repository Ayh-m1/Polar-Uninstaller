using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PolarUninstallerWpf.Services;

public sealed partial class DashboardStorageService
{
    private static string cacheDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PolarUninstallerWPF-Development","StorageCache");
    private static readonly SemaphoreSlim DiskGate=new(1,1);
    private static bool loaded;
    public static string? CachePersistenceError {get;private set;}
    public static void UseCacheDirectory(string directory)
    {lock(CacheGate){cacheDirectory=Path.GetFullPath(directory);Cache.Clear();LastSnapshot=null;loaded=false;cacheVersion++;cacheEpoch++;RecentChanges.Clear();}}
    public static async Task LoadCacheAsync()
    {
        await DiskGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string directory;
            long epoch;
            lock(CacheGate)
            {
                if(loaded)return;
                directory=cacheDirectory;
                epoch=cacheEpoch;
            }
            var snapshots=await Task.Run(()=>Directory.Exists(directory)
                ?Directory.EnumerateFiles(directory,"*.json").Select(ReadSnapshot).OfType<StorageSnapshot>().ToArray()
                :[]).ConfigureAwait(false);
            lock(CacheGate)
            {
                if(epoch!=cacheEpoch)return;
                foreach(var snapshot in snapshots.OrderByDescending(s=>s.CompletedAt).Take(4).Reverse())Cache[snapshot.Root]=snapshot;
                LastSnapshot=Cache.Values.OrderByDescending(s=>s.CompletedAt).FirstOrDefault();
                loaded=true;
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){CachePersistenceError=e.Message;}
        finally{DiskGate.Release();}
    }
    private static StorageSnapshot? ReadSnapshot(string file)
    {
        try
        {
            using var stream=File.OpenRead(file);
            var snapshot=JsonSerializer.Deserialize<StorageSnapshot>(stream);
            return snapshot is { Root:not null, Largest:not null, LargestFolders:not null, FileIndex:not null,
                FolderIndex:not null, HiddenPaths:not null, AppliedChanges:not null, RemovedPaths:not null } &&
                Path.IsPathFullyQualified(snapshot.Root)?snapshot:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    private static Task SaveCacheAsync()=>Task.Run(async()=>
    {
        await DiskGate.WaitAsync().ConfigureAwait(false);
        try
        {
            StorageSnapshot[] snapshots;lock(CacheGate)snapshots=Cache.Values.OrderByDescending(s=>s.CompletedAt).Take(4).ToArray();
            Directory.CreateDirectory(cacheDirectory);var retained=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var snapshot in snapshots)
            {
                string file=Path.Combine(cacheDirectory,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Root.ToUpperInvariant())))+".json");retained.Add(file);
                string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    await using(var stream=File.Create(temp))
                        await JsonSerializer.SerializeAsync(stream,snapshot).ConfigureAwait(false);
                    File.Move(temp,file,true);
                }
                finally{if(File.Exists(temp))File.Delete(temp);}
            }
            // This directory contains only our generated cache records.
            foreach(string file in Directory.EnumerateFiles(cacheDirectory,"*.json"))if(!retained.Contains(file))File.Delete(file);
            CachePersistenceError=null;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){CachePersistenceError=e.Message;CrashDiagnostics.Record("Storage cache",e);}
        finally{DiskGate.Release();}
    });
    public static async Task ApplyChangesAsync(FileChangeBatch batch)
    {
        await LoadCacheAsync().ConfigureAwait(false);
        await Task.Run(()=>
        {
            lock(CacheGate)
            {
                foreach(string root in Cache.Keys.ToArray())Cache[root]=StorageCacheUpdates.Apply(Cache[root],batch);
                if(LastSnapshot is {} last&&Cache.TryGetValue(last.Root,out var updated))LastSnapshot=updated;
                cacheVersion++;RecentChanges.Enqueue((cacheVersion,batch));while(RecentChanges.Count>1024)RecentChanges.Dequeue(); // Reconcile in-flight scans before publishing.
            }
        }).ConfigureAwait(false);
        await SaveCacheAsync().ConfigureAwait(false);
    }
    public static Task FlushCacheAsync()=>SaveCacheAsync();
}
