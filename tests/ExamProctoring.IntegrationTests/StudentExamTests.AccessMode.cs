using System.Net;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// The access mode is enforced on attempt creation and on resume, not only in the exam list.
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task AccessMode_IsEnforcedOnStartAndResume()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var seeded = await SeedOpenExamAsync(student.Id);
        var token = (await WebLoginAsync(student)).AccessToken;

        var started = await StartAsync(seeded.ExamId, token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var attemptId = (await JsonAsync(started)).RootElement.GetProperty("id").GetGuid();

        // The instructor switches the exam to groups; the student is in no assigned group.
        await SetModeAsync(seeded.ExamId, ExamAccessMode.SpecificGroups);
        using (await AssertProblemAsync(await Web(HttpMethod.Post, $"/api/exams/{seeded.ExamId}/attempts", token), HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }
        Assert.Equal(HttpStatusCode.NotFound, (await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token)).StatusCode);

        // No mode at all: nobody.
        await SetModeAsync(seeded.ExamId, null);
        Assert.Equal(HttpStatusCode.NotFound, (await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token)).StatusCode);

        // All active students: resuming works again, and another student can start.
        await SetModeAsync(seeded.ExamId, ExamAccessMode.AllActiveStudents);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Get, $"/api/attempts/{attemptId}", token)).StatusCode);
            var other = await _api.CreateUserAsync(RoleNames.Student);
            Assert.Equal(HttpStatusCode.OK, (await StartAsync(seeded.ExamId, (await WebLoginAsync(other)).AccessToken)).StatusCode);
        }
        finally
        {
            // Don't leave a running exam visible to every student: other tests count a new student's exams exactly.
            await SetModeAsync(seeded.ExamId, ExamAccessMode.SpecificStudents);
        }
    }

    private async Task SetModeAsync(Guid examId, ExamAccessMode? mode)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Exams.Where(e => e.Id == examId).ExecuteUpdateAsync(s => s.SetProperty(e => e.AccessMode, mode), Ct);
    }
}
