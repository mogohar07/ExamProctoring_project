using ExamProctoring.Application.Accounts.Students;
using ExamProctoring.Application.Common;

namespace ExamProctoring.UnitTests.Accounts;

// Phase 11 (B3, Q13): Academic ID and National ID rules, the generated university email and the keyed National ID hash.
public sealed class AcademicIdentityRulesTests
{
    private static readonly StudentAccountOptions Options = new() { UniversityDomain = "Uni.Edu.EG" };

    [Theory]
    [InlineData("  2023 0001 ", "20230001")]
    [InlineData("٢٠٢٣٠٠٠١", "20230001")]                    // Arabic-Indic digits
    [InlineData("۲۰۲۳۰۰۰۱", "20230001")]                    // Extended Arabic-Indic digits
    [InlineData("2.9801011234567E+13", "29801011234567")]   // Excel scientific notation
    [InlineData("29801011234567.0", "29801011234567")]
    [InlineData("0012345", "0012345")]                      // leading zeros stay
    [InlineData("2023​0001", "20230001")]              // zero-width space
    [InlineData(null, "")]
    public void Normalize_CleansWhatSpreadsheetsDo(string? input, string expected) =>
        Assert.Equal(expected, AcademicIdentityRules.Normalize(input));

    [Theory]
    [InlineData("29801011234567", true)]
    [InlineData("30502291234567", false)]  // 2005 was not a leap year
    [InlineData("30402291234567", true)]   // 2004 was
    [InlineData("19801011234567", false)]  // century digit
    [InlineData("29800011234567", false)]  // month 0
    [InlineData("2980101123456", false)]   // 13 digits
    [InlineData("2980101123456A", false)]
    public void EgyptianNationalId_ChecksLengthCenturyAndBirthDate(string id, bool valid) =>
        Assert.Equal(valid, AcademicIdentityRules.IsValidEgyptian(id));

    [Fact]
    public void AnyFormat_AcceptsPassportsButNotSymbols()
    {
        Assert.Null(AcademicIdentityRules.NationalIdError("A1234567", NationalIdFormat.Any));
        Assert.NotNull(AcademicIdentityRules.NationalIdError("A12-34567", NationalIdFormat.Any));
        Assert.NotNull(AcademicIdentityRules.NationalIdError("A1234567", NationalIdFormat.Egyptian));
    }

    [Theory]
    [InlineData("20230001", null)]
    [InlineData("CS2023A", null)]
    [InlineData("ab", "Academic ID has an invalid format.")]
    [InlineData("2023-0001", "Academic ID has an invalid format.")]
    [InlineData("", "Academic ID is required.")]
    public void AcademicId_FollowsTheConfiguredPattern(string id, string? error) =>
        Assert.Equal(error, AcademicIdentityRules.AcademicIdError(id, Options));

    [Fact]
    public void UniversityEmail_IsTheAcademicIdAtTheDomain_InLowerCase()
    {
        Assert.Equal("cs2023a@uni.edu.eg", AcademicIdentityRules.UniversityEmail("CS2023A", Options));
        Assert.Equal("uni.edu.eg", Options.EffectiveInstitutionCode);
        Assert.True(AcademicIdentityRules.IsValidUniversityEmail(AcademicIdentityRules.UniversityEmail("20230001", Options)));
    }

    [Fact]
    public void NationalIdHash_IsKeyed_Stable_AndNeverTheNumber()
    {
        var key = new byte[32];
        var otherKey = Enumerable.Repeat((byte)7, 32).ToArray();
        var hash = AcademicIdentityRules.NationalIdHash("29801011234567", key);

        Assert.Equal(64, hash.Length);
        Assert.DoesNotContain("29801011234567", hash);
        Assert.Equal(hash, AcademicIdentityRules.NationalIdHash("29801011234567", key));
        Assert.NotEqual(hash, AcademicIdentityRules.NationalIdHash("29801011234567", otherKey));
        Assert.Equal(AcademicIdentityRules.NationalIdHash("a1234567", key), AcademicIdentityRules.NationalIdHash("A1234567", key));
    }

    [Theory]
    [InlineData("  Ahmed   Mohamed ", "ahmed mohamed")]
    [InlineData("أحمد محمد", "احمد محمد")]
    [InlineData("فاطمة", "فاطمه")]
    public void NameKey_IgnoresCaseSpacesAndArabicLetterVariants(string name, string key) =>
        Assert.Equal(key, AcademicIdentityRules.NameKey(name));

    [Theory]
    [InlineData("", false)]
    [InlineData("c2hvcnQ=", false)]           // 5 bytes
    [InlineData("not base64!", false)]
    public void HashKey_MustBeBase64OfAtLeast32Bytes(string key, bool configured) =>
        Assert.Equal(configured, new StudentAccountOptions { UniversityDomain = "uni.test", NationalIdHashKey = key }.IsConfigured);

    [Fact]
    public void Options_AreConfigured_OnlyWithADomainAndAKey()
    {
        var key = Convert.ToBase64String(new byte[32]);
        Assert.True(new StudentAccountOptions { UniversityDomain = "uni.test", NationalIdHashKey = key }.IsConfigured);
        Assert.False(new StudentAccountOptions { NationalIdHashKey = key }.IsConfigured);
        Assert.Equal(InitialPasswordMode.ActivationLink, new StudentAccountOptions().InitialPassword);
    }
}
