namespace ExamProctoring.Application.Identity;

// GET/POST /api/me/face and /api/admin/accounts/{id}/face. The photo itself is never part of a response (the admin reads
// it with GET .../face/image). ServiceEnabled tells the client whether registration can work on this server.
public sealed record FaceRegistrationResponse(bool Registered, DateTimeOffset? RegisteredAt, bool ServiceEnabled)
{
    // Admin view only: who registered it (the student themself or an admin) and the scores reported at registration.
    public bool? RegisteredBySelf { get; init; }

    public decimal? QualityScore { get; init; }

    public decimal? LivenessScore { get; init; }

    public string? Model { get; init; }

    // GET /api/me/face: whether an Academic ID card photo is on file (uploaded by the Admin or by the student). When it is
    // and no face is registered, the client calls POST /api/me/identity-card/use-existing instead of asking for an upload.
    public bool? IdentityCardOnFile { get; init; }

    // GET /api/me/face: the live camera check could not use the registered photo (it needs exactly one clear face), so
    // the student may upload the card again (POST /api/me/identity-card), although one is registered.
    public bool? NewPhotoNeeded { get; init; }
}

// POST /api/exams/{id}/identity-verification. Scores and thresholds are stored but not returned to the student.
public sealed record IdentityVerificationResponse(
    bool Verified,
    IReadOnlyList<string> Problems,
    DateTimeOffset CheckedAt,
    DateTimeOffset? ExpiresAt);

// The photo sent for registration or a pre-exam check: a JPEG or PNG of at most 2 MB (the AI service limit), recognised
// by its content (IdentityImageInspector), never by the file name or the client's Content-Type.
public static class FacePhoto
{
    public const long MaxBytes = 2 * 1024 * 1024;

    public static string? Detect(byte[] content)
    {
        if (content.Length == 0 || content.Length > MaxBytes)
            return null;
        var type = Accounts.IdentityImageInspector.Detect(content);
        return type is Accounts.IdentityImageInspector.Jpeg or Accounts.IdentityImageInspector.Png ? type : null;
    }

    // The field error for a missing or invalid photo, or null when it is a usable JPEG or PNG.
    public static Common.AppError? Problem(Accounts.UploadedFile? photo, string field = "photo")
    {
        string? message = null;
        if (photo is null || photo.Content.Length == 0)
            message = "The photo is required.";
        else if (photo.Content.Length > MaxBytes)
            message = "The photo must be at most 2 MB.";
        else if (Detect(photo.Content) is null)
            message = "The photo must be a valid JPG or PNG image.";
        return message is null
            ? null
            : new Common.AppError(Common.ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { [field] = [message] });
    }
}
