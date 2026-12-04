using System.Buffers;
using System.Security.Cryptography;

namespace bBasket.Infrastructure.Storage;

public interface IObjectStorage
{
    Task<IPendingObject> StageAsync(Guid workspaceId, Stream content, long maxBytes, CancellationToken cancellationToken);
    Stream OpenRead(Guid workspaceId, Guid key);
    IEnumerable<StoredObject> ListOrphanCandidates(DateTimeOffset cutoff);
    void Delete(StoredObject candidate);
}

public interface IPendingObject : IDisposable
{
    Guid Key { get; }
    long Bytes { get; }
    string Sha256 { get; }
    Stream OpenRead();
    void Promote();
}

public readonly record struct StoredObject(Guid WorkspaceId, Guid Key, bool Temporary);

public sealed class ObjectSizeLimitException : Exception;

public sealed class FileSystemObjectStorage
    : IObjectStorage
{
    private readonly string? root;

    public FileSystemObjectStorage(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return;
        if (!Path.IsPathFullyQualified(rootPath))
        {
            throw new ArgumentException("Storage root must be an absolute path.", nameof(rootPath));
        }

        root = Path.GetFullPath(rootPath);
        CheckAncestors(new DirectoryInfo(root));
        Directory.CreateDirectory(root);
    }

    public async Task<IPendingObject> StageAsync(Guid workspaceId, Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        var key = Guid.NewGuid();
        var directory = GetWorkspaceDirectory(workspaceId);
        Directory.CreateDirectory(directory);
        RejectLink(directory);
        var temporary = Path.Combine(directory, $"{key:N}.part");
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = 0;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int received;
                while ((received = await content.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
                {
                    length += received;
                    if (length > maxBytes)
                    {
                        throw new ObjectSizeLimitException();
                    }

                    hash.AppendData(buffer, 0, received);
                    await output.WriteAsync(buffer.AsMemory(0, received), cancellationToken);
                }
                output.Flush(flushToDisk: true);
            }

            return new PendingObject(key, length, Convert.ToHexStringLower(hash.GetHashAndReset()), temporary,
                Path.Combine(directory, $"{key:N}.blob"));
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public Stream OpenRead(Guid workspaceId, Guid key)
        => OpenChecked(GetPath(workspaceId, key, temporary: false));

    public IEnumerable<StoredObject> ListOrphanCandidates(DateTimeOffset cutoff)
    {
        var directoryRoot = new DirectoryInfo(RequireRoot());
        CheckAncestors(directoryRoot);
        foreach (var directory in directoryRoot.EnumerateDirectories())
        {
            if (!Guid.TryParseExact(directory.Name, "N", out var workspaceId) ||
                directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            foreach (var file in directory.EnumerateFiles())
            {
                if ((file.Extension is ".blob" or ".part") && file.LastWriteTimeUtc < cutoff.UtcDateTime &&
                    !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var key))
                {
                    yield return new StoredObject(workspaceId, key, file.Extension == ".part");
                }
            }
        }
    }

    public void Delete(StoredObject candidate)
    {
        var path = GetPath(candidate.WorkspaceId, candidate.Key, candidate.Temporary);
        RejectLink(path);
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { /* the workspace folder does not exist: nothing to delete, same as a missing file */ }
    }

    private string GetPath(Guid workspaceId, Guid key, bool temporary)
        => Path.Combine(GetWorkspaceDirectory(workspaceId), $"{key:N}.{(temporary ? "part" : "blob")}");

    private string GetWorkspaceDirectory(Guid workspaceId)
    {
        var directory = Path.Combine(RequireRoot(), workspaceId.ToString("N"));
        CheckAncestors(new DirectoryInfo(directory));
        return directory;
    }

    private string RequireRoot() => root ?? throw new ReceiptStorageException(503, "storage_unavailable");

    private static void CheckAncestors(DirectoryInfo? directory)
    {
        for (var current = directory; current is not null; current = current.Parent)
        {
            RejectLink(current.FullName);
        }
    }

    private static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Storage links are forbidden.");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // Write paths can contain directories that do not yet exist.
        }
    }

    private static FileStream OpenChecked(string path)
    {
        CheckAncestors(Directory.GetParent(path));
        RejectLink(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private sealed class PendingObject(Guid key, long bytes, string sha256, string temporary, string destination)
        : IPendingObject
    {
        public Guid Key => key;
        public long Bytes => bytes;
        public string Sha256 => sha256;
        public Stream OpenRead() => OpenChecked(temporary);

        public void Promote()
        {
            CheckAncestors(Directory.GetParent(temporary));
            RejectLink(temporary);
            File.Move(temporary, destination, overwrite: false);
        }

        public void Dispose() => File.Delete(temporary);
    }
}
