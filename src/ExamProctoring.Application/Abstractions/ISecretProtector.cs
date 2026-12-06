namespace ExamProctoring.Application.Abstractions;

// Encrypts sensitive values at rest (identity document numbers and images) with the application's data protection keys.
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedText);

    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] protectedData);
}

// Private storage for identity document images, outside the web root. Keys are random names chosen by the server.
public interface IIdentityDocumentStore
{
    Task SaveAsync(string storageKey, byte[] content, CancellationToken cancellationToken);

    Task<byte[]?> ReadAsync(string storageKey, CancellationToken cancellationToken);

    Task DeleteAsync(string storageKey, CancellationToken cancellationToken);
}
