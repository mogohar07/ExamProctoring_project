namespace ExamProctoring.Domain.Users;

// The kind of identity document an administrator provides for a student (POST /api/admin/students).
public enum IdentityDocumentKind
{
    NationalId,
    CollegeId
}

// One identity document of a student: the number printed on it and a photo. The number is stored encrypted
// (ProtectedNumber); the photo is stored encrypted outside the web root under a random StorageKey. Neither is ever part of
// an ordinary API response; Admins read them through the audited identity-document endpoints only.
public class IdentityDocument
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public IdentityDocumentKind Kind { get; set; }

    // The document number, encrypted with the application's data protection keys.
    public string ProtectedNumber { get; set; } = string.Empty;

    // Random name of the stored (encrypted) image; never a path given by a client.
    public string StorageKey { get; set; } = string.Empty;

    // The image format detected from the file content: image/jpeg, image/png or image/webp.
    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DateTimeOffset UploadedAt { get; set; }

    public Guid UploadedById { get; set; }
}
