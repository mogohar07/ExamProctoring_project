using System.Security.Cryptography;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Unique, valid Academic IDs and Egyptian National IDs for the Phase 11 student tests. Academic IDs and National IDs are
// unique per institution in the database, so every test takes fresh ones.
public static class StudentIdentities
{
    private static int _next = RandomNumberGenerator.GetInt32(1_000_000);

    // Letters and digits only, as StudentAccounts:AcademicIdPattern allows by default.
    public static string NewAcademicId() => "S" + Guid.NewGuid().ToString("N")[..12];

    // 14 digits: century 3 (2000s), a valid birth date and 7 more digits that are unique within this test run.
    public static string NewNationalId()
    {
        var n = Interlocked.Increment(ref _next);
        var month = n % 12 + 1;
        var day = n / 12 % 28 + 1;
        return $"30{n / 336 % 10}{month:00}{day:00}{n % 10_000_000:0000000}";
    }

    public static string UniversityEmail(string academicId) => $"{academicId}@{ApiFactory.UniversityDomain}".ToLowerInvariant();
}
