namespace ExamProctoring.Application.Common;

// Student accounts created by the per-course import and by an Admin (Phase 11, TL-B, U-6). Section "StudentAccounts".
// Nothing here has a built-in university: with no UniversityDomain or NationalIdHashKey, the import and Admin student
// creation refuse to run (student_accounts_not_configured) instead of guessing.
public sealed class StudentAccountOptions
{
    public const string SectionName = "StudentAccounts";

    // The part after @ of every generated university email: {AcademicId}@{UniversityDomain} (U-6), for example
    // "sha.edu.eg". Never hard-coded; empty means not configured.
    public string UniversityDomain { get; set; } = string.Empty;

    // The institution the Academic IDs belong to. Academic IDs are unique per institution, so a second university later
    // needs no data migration (Q1, safe default). Empty means the UniversityDomain, in lower case.
    public string InstitutionCode { get; set; } = string.Empty;

    // How a new student gets a first password. NationalId is TL-B: the National ID is the initial password and is
    // written in the account email; it is a security-sensitive legacy rule and must be chosen explicitly in
    // configuration. ActivationLink (the default) sends a single-use link and the student chooses a password, like
    // instructors (TL-A).
    public InitialPasswordMode InitialPassword { get; set; } = InitialPasswordMode.ActivationLink;

    // Allowed Academic IDs (it becomes the part before @, so only letters and digits). Kept as text: leading zeros stay.
    public string AcademicIdPattern { get; set; } = "^[A-Za-z0-9]{3,30}$";

    // Egyptian (Q13 safe default): 14 digits, starting with 2 or 3, with a valid birth date. Any: 5 to 20 letters and
    // digits, for passports and other formats.
    public NationalIdFormat NationalIdFormat { get; set; } = NationalIdFormat.Egyptian;

    // Secret key (Base64, at least 32 bytes) for the keyed National ID hash. Store it in user secrets or the
    // environment, never in appsettings.json. Changing it makes existing hashes useless for conflict checks.
    public string NationalIdHashKey { get; set; } = string.Empty;

    public string EffectiveInstitutionCode =>
        (string.IsNullOrWhiteSpace(InstitutionCode) ? UniversityDomain : InstitutionCode).Trim().ToLowerInvariant();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(UniversityDomain) && HashKeyBytes() is not null;

    // The decoded hash key, or null when it is missing or shorter than 32 bytes.
    public byte[]? HashKeyBytes()
    {
        if (string.IsNullOrWhiteSpace(NationalIdHashKey))
            return null;
        try
        {
            var bytes = Convert.FromBase64String(NationalIdHashKey.Trim());
            return bytes.Length >= 32 ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public enum InitialPasswordMode
{
    ActivationLink,
    NationalId
}

public enum NationalIdFormat
{
    Egyptian,
    Any
}
