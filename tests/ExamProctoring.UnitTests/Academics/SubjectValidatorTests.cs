using ExamProctoring.Application.Academics;

namespace ExamProctoring.UnitTests.Academics;

public class SubjectValidatorTests
{
    private readonly SubjectRequestValidator _subject = new();
    private readonly SubjectListQueryValidator _list = new();

    [Fact]
    public void Subject_AcademicYearAndSemester_AreOptional() =>
        Assert.True(_subject.Validate(new SubjectRequest("Databases", null, null)).IsValid);

    [Fact]
    public void Subject_AcceptsAcademicYearAndSemester_UpToTheirLimits()
    {
        Assert.True(_subject.Validate(new SubjectRequest("Databases", "CS301", null, "2026/2027", "Fall")).IsValid);
        Assert.True(_subject.Validate(new SubjectRequest("Databases", null, null, new string('y', 20), new string('s', 30))).IsValid);
    }

    [Fact]
    public void Subject_RefusesAnAcademicYearOrSemesterThatIsTooLong()
    {
        var result = _subject.Validate(new SubjectRequest("Databases", null, null, new string('y', 21), new string('s', 31)));

        Assert.Contains(result.Errors, e => e.PropertyName == "AcademicYear" && e.ErrorMessage == "Academic year must be at most 20 characters.");
        Assert.Contains(result.Errors, e => e.PropertyName == "Semester" && e.ErrorMessage == "Semester must be at most 30 characters.");
    }

    [Fact]
    public void Subject_RefusesControlCharacters_InTheNewFields()
    {
        var result = _subject.Validate(new SubjectRequest("Databases", null, null, "2026\n2027", "Fall\t"));

        Assert.Contains(result.Errors, e => e.PropertyName == "AcademicYear");
        Assert.Contains(result.Errors, e => e.PropertyName == "Semester");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Active")]
    [InlineData("archived")]
    public void SubjectList_StatusFilter_IsOptional_AndCaseInsensitive(string? status) =>
        Assert.True(_list.Validate(new SubjectListQuery(null, null, null, status)).IsValid);

    [Theory]
    [InlineData("Deleted")]
    [InlineData("1")]
    [InlineData("")]
    public void SubjectList_RefusesAnUnknownStatus(string status)
    {
        var error = Assert.Single(_list.Validate(new SubjectListQuery(null, null, null, status)).Errors);

        Assert.Equal("Status", error.PropertyName);
        Assert.Equal("Status must be Active or Archived.", error.ErrorMessage);
    }

    [Fact]
    public void SubjectList_KeepsThePagingRules()
    {
        var result = _list.Validate(new SubjectListQuery(new string('s', 201), 0, 101, null));

        Assert.Equal(["Search", "Page", "PageSize"], result.Errors.Select(e => e.PropertyName).ToArray());
    }
}
