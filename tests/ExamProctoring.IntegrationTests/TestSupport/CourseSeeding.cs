using ExamProctoring.Domain.Academics;
using ExamProctoring.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Phase 12 (TL-E): a published exam goes to every student actively enrolled in its course, so tests that publish an exam
// need a course taught by the instructor with at least one enrolled student. Written directly to the database.
public static class CourseSeeding
{
    public static async Task<Guid> SeedCourseAsync(ApiFactory factory, Guid instructorId, params Guid[] studentIds)
    {
        var now = DateTimeOffset.UtcNow;
        var course = new Subject
        {
            Id = Guid.NewGuid(), Name = $"Course {Guid.NewGuid():N}", CreatedAt = now, UpdatedAt = now, ResponsibleInstructorId = instructorId,
        };
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Subjects.Add(course);
        db.SubjectInstructors.Add(new SubjectInstructor { SubjectId = course.Id, InstructorId = instructorId, AssignedAt = now });
        db.SubjectStudents.AddRange(studentIds.Select(s => new SubjectStudent { SubjectId = course.Id, StudentId = s, AssignedAt = now }));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return course.Id;
    }
}
