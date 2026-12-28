using System.Text;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Common;
using Microsoft.Extensions.Options;

namespace ExamProctoring.UnitTests.Accounts;

// Identity photos are accepted by their content, never by file name or declared type. Since Phase 11 (U-6) the student
// form needs a valid Academic ID and National ID number; the photos and the college ID pair are optional.
public sealed class IdentityDocumentValidationTests
{
    private readonly CreateStudentRequestValidator _validator = new(Options.Create(new StudentAccountOptions { UniversityDomain = "uni.test" }));

    [Fact]
    public void Inspector_RecognisesRealImageStructures()
    {
        Assert.Equal("image/png", IdentityImageInspector.Detect(TestImages.Png()));
        Assert.Equal("image/jpeg", IdentityImageInspector.Detect(TestImages.Jpeg()));
        Assert.Equal("image/webp", IdentityImageInspector.Detect(TestImages.WebP()));
    }

    [Fact]
    public void Inspector_RejectsRenamedOrTruncatedFiles()
    {
        // A script renamed to .png, a PNG cut short (no IEND), a JPEG without its end marker, a tiny header-only file.
        Assert.Null(IdentityImageInspector.Detect(Encoding.UTF8.GetBytes("<script>alert(1)</script>" + new string(' ', 100))));
        var png = TestImages.Png();
        Assert.Null(IdentityImageInspector.Detect(png[..^12]));
        var jpeg = TestImages.Jpeg();
        Assert.Null(IdentityImageInspector.Detect(jpeg[..^2]));
        Assert.Null(IdentityImageInspector.Detect(png[..20]));
        // A WebP whose RIFF size does not match the file.
        var webp = TestImages.WebP();
        Assert.Null(IdentityImageInspector.Detect([.. webp, .. new byte[10]]));
    }

    [Fact]
    public void Student_WithNationalIdNumberOnly_IsValid() =>
        Assert.True(_validator.Validate(Request(nationalNumber: "29801011234567")).IsValid);

    [Fact]
    public void Student_WithNationalIdPhoto_AndCollegeId_IsValid() =>
        Assert.True(_validator.Validate(Request(nationalNumber: "29801011234567", nationalImage: Photo(TestImages.Png()),
            collegeNumber: "CS-2024-001", collegeImage: Photo(TestImages.Jpeg()))).IsValid);

    // Phase 11 (U-6): the National ID number is required; it is the student's identity and, by TL-B, the first password.
    [Fact]
    public void Student_WithoutNationalId_FailsOnNationalIdNumber()
    {
        var error = Assert.Single(_validator.Validate(Request(collegeNumber: "CS-2024-001", collegeImage: Photo(TestImages.Jpeg()))).Errors);
        Assert.Equal("NationalIdNumber", error.PropertyName);
    }

    [Theory]
    [InlineData("1234567890123")]   // 13 digits
    [InlineData("19801011234567")]  // century digit 1
    [InlineData("29813011234567")]  // month 13
    [InlineData("2980101123456X")]
    public void Student_WithInvalidEgyptianNationalId_IsRejected(string number)
    {
        var error = Assert.Single(_validator.Validate(Request(nationalNumber: number)).Errors);
        Assert.Equal("NationalIdNumber", error.PropertyName);
        Assert.DoesNotContain(number, error.ErrorMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("2023-001")]
    [InlineData("2023 001@x")]
    public void Student_WithMissingOrInvalidAcademicId_IsRejected(string? academicId)
    {
        var error = Assert.Single(_validator.Validate(Request(nationalNumber: "29801011234567", academicId: academicId)).Errors);
        Assert.Equal("AcademicId", error.PropertyName);
    }

    [Fact]
    public void CollegeNumber_WithoutPhoto_IsRejected_ButPhoto_WithoutNumber_IsAccepted()
    {
        var errors = _validator.Validate(Request(nationalNumber: "29801011234567", collegeNumber: "CS-1")).Errors;
        Assert.Contains(errors, e => e.PropertyName == "CollegeIdImage");
        // The form keeps only the card photo; the card is recorded under the student's Academic ID.
        errors = _validator.Validate(Request(nationalNumber: "29801011234567", collegeImage: Photo(TestImages.Png()))).Errors;
        Assert.Empty(errors);
    }

    [Fact]
    public void Photo_ThatIsNotAnImage_IsRejected()
    {
        var errors = _validator.Validate(Request(nationalNumber: "29801011234567", nationalImage: Photo(Encoding.UTF8.GetBytes(new string('x', 200))))).Errors;
        var error = Assert.Single(errors);
        Assert.Equal("NationalIdImage", error.PropertyName);
        Assert.Equal("The photo must be a valid JPG, PNG or WebP image.", error.ErrorMessage);
    }

    [Fact]
    public void CollegeNumber_LongerThan30_IsRejected()
    {
        var errors = _validator.Validate(Request(nationalNumber: "29801011234567", collegeNumber: new string('1', 31), collegeImage: Photo(TestImages.Png()))).Errors;
        Assert.Contains(errors, e => e.PropertyName == "CollegeStudentId");
    }

    [Fact]
    public void SubjectIds_MustBeIds_AndAtMost50()
    {
        string[] Ids(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid().ToString()).ToArray();
        string[][] refused = [["not-an-id"], [.. Ids(1), "not-an-id"], Ids(CreateStudentRequest.MaxCourses + 1)];
        foreach (var ids in refused)
        {
            var error = Assert.Single(_validator.Validate(Request(nationalNumber: "29801011234567", subjectIds: ids)).Errors);
            Assert.Equal("SubjectId", error.PropertyName);
        }

        foreach (var count in new[] { 0, 1, 3, CreateStudentRequest.MaxCourses })
            Assert.True(_validator.Validate(Request(nationalNumber: "29801011234567", subjectIds: Ids(count))).IsValid);
    }

    [Fact]
    public void ToString_NeverShowsNumbersOrContent()
    {
        var request = Request(nationalNumber: "29801011234567", nationalImage: Photo(TestImages.Png()));
        Assert.DoesNotContain("29801011234567", request.ToString());
        Assert.DoesNotContain("20230001", request.ToString());
        Assert.DoesNotContain("29801011234567", request.NationalIdImage!.ToString());
    }

    private static UploadedFile Photo(byte[] content) => new("photo.bin", content);

    private static CreateStudentRequest Request(
        string? nationalNumber = null, UploadedFile? nationalImage = null, string? collegeNumber = null, UploadedFile? collegeImage = null,
        string? academicId = "20230001", params string[] subjectIds) =>
        new("Sara Ahmed", academicId, nationalNumber, nationalImage, collegeNumber, collegeImage, subjectIds);
}
