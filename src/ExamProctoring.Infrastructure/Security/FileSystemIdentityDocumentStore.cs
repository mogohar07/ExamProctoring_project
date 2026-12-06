using ExamProctoring.Application.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Security;

// Stores (already encrypted) identity document images as files named by their server-generated key. A key must be a
// 32-character lowercase hex string, so no client value can reach the file system path.
public sealed class FileSystemIdentityDocumentStore(IOptions<IdentityDocumentOptions> options, IHostEnvironment environment)
    : IIdentityDocumentStore
{
    public async Task SaveAsync(string storageKey, byte[] content, CancellationToken cancellationToken)
    {
        var path = PathFor(storageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(content, cancellationToken);
    }

    public async Task<byte[]?> ReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        var path = PathFor(storageKey);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken) : null;
    }

    public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        var path = PathFor(storageKey);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private string PathFor(string storageKey)
    {
        if (storageKey.Length != 32 || !storageKey.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new ArgumentException("Invalid storage key.", nameof(storageKey));
        }

        var root = Path.GetFullPath(options.Value.RootPath, environment.ContentRootPath);
        return Path.Combine(root, storageKey[..2], storageKey + ".bin");
    }
}
