using ExamProctoring.Application.Accounts;

namespace ExamProctoring.UnitTests.Accounts;

// Instructor creation uses the same full-name and email rules as student sign-up (§2.2).
public sealed class CreateInstructorRequestValidatorTests
{
    private readonly CreateInstructorRequestValidator _validator = new();

    [Theory]
    [InlineData("Dr. Mona Hassan", "mona@university.edu")]
    [InlineData("محمد عبد الله", "محمد@مثال.مصر")]
    [InlineData("O'Brien-Smith", "o'brien@university.edu")]
    public void ValidRequest_HasNoErrors(string fullName, string email) =>
        Assert.True(_validator.Validate(new CreateInstructorRequest(fullName, email)).IsValid);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mona\u0007Hassan")]
    public void InvalidFullName_IsRejected(string? fullName) =>
        AssertOnlyFieldFails(new CreateInstructorRequest(fullName, "mona@university.edu"), nameof(CreateInstructorRequest.FullName));

    [Fact]
    public void FullName_IsLimitedTo150CharactersAfterTrimming()
    {
        Assert.True(_validator.Validate(new CreateInstructorRequest("  " + new string('a', 150) + "  ", "mona@university.edu")).IsValid);
        AssertOnlyFieldFails(new CreateInstructorRequest(new string('a', 151), "mona@university.edu"), nameof(CreateInstructorRequest.FullName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("a b@example.com")]
    [InlineData("mona​@example.com")]
    public void InvalidEmail_IsRejected(string? email) =>
        AssertOnlyFieldFails(new CreateInstructorRequest("Mona Hassan", email), nameof(CreateInstructorRequest.Email));

    // Phase 11 (TL-B, K2): the admin "create student" response has no password field at all, and does not print the
    // Academic ID or email either.
    [Fact]
    public void StudentResponse_HasNoPasswordValue()
    {
        Assert.DoesNotContain(typeof(CreateStudentResponse).GetProperties(),
            p => p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase) && p.Name != nameof(CreateStudentResponse.InitialPassword));
        var response = new CreateStudentResponse(Guid.NewGuid(), "Mona", "20231234@uni.test", "Student", "20231234", "Active", "national_id", null, []);
        Assert.DoesNotContain("20231234", response.ToString());
    }

    // TL-A (A8): the instructor response has no password field at all.
    [Fact]
    public void InstructorResponse_HasNoPasswordField() =>
        Assert.DoesNotContain(typeof(CreateInstructorResponse).GetProperties(), p => p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void CourseIds_AreOptional_AndMustBeIds()
    {
        Assert.True(_validator.Validate(new CreateInstructorRequest("Mona Hassan", "mona@university.edu")).IsValid);
        Assert.True(_validator.Validate(new CreateInstructorRequest("Mona Hassan", "mona@university.edu", [Guid.NewGuid().ToString()])).IsValid);
        AssertOnlyFieldFails(new CreateInstructorRequest("Mona Hassan", "mona@university.edu", ["not-an-id"]), nameof(CreateInstructorRequest.CourseIds));
        AssertOnlyFieldFails(new CreateInstructorRequest("Mona Hassan", "mona@university.edu", [null]), nameof(CreateInstructorRequest.CourseIds));
        var tooMany = Enumerable.Range(0, CreateInstructorRequest.MaxCourses + 1).Select(_ => (string?)Guid.NewGuid().ToString()).ToList();
        AssertOnlyFieldFails(new CreateInstructorRequest("Mona Hassan", "mona@university.edu", tooMany), nameof(CreateInstructorRequest.CourseIds));
    }

    private void AssertOnlyFieldFails(CreateInstructorRequest request, string field)
    {
        var result = _validator.Validate(request);

        Assert.False(result.IsValid);
        Assert.All(result.Errors, e => Assert.Equal(field, e.PropertyName));
    }
}
