using ExamProctoring.Application.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace ExamProctoring.Infrastructure.Security;

// ASP.NET Core Data Protection (AES-256-CBC + HMACSHA256 by default). The key ring location is configured in
// DependencyInjection (IdentityDocuments:KeysPath); losing the keys makes stored identity documents unreadable.
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    public const string Purpose = "Examora.IdentityDocuments.v1";

    private readonly IDataProtector protector = provider.CreateProtector(Purpose);

    public string Protect(string plaintext) => protector.Protect(plaintext);

    public string Unprotect(string protectedText) => protector.Unprotect(protectedText);

    public byte[] Protect(byte[] plaintext) => protector.Protect(plaintext);

    public byte[] Unprotect(byte[] protectedData) => protector.Unprotect(protectedData);
}
