using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.Exams;

// Which exams an instructor may manage (Phase 10; Q8 and Q17, decided 5 December 2026). One rule, used by every
// instructor endpoint that reads or changes an exam, its questions, attempts, grading, results or proctoring review:
//   - an exam that belongs to a course: every instructor currently assigned to that course (SubjectInstructors), the
//     responsible instructor and the co-instructors alike. An instructor removed from the course, or replaced as its
//     responsible instructor, loses access at once, also to the exams they created;
//   - an exam with no course (created before courses were required): only its owner (Exam.OwnerId), who is its creator
//     unless ownership was moved.
// Exam.InstructorId stays the creator and is never rewritten, so history is unchanged. Exam.OwnerId is the current owner
// (U-21); for a course exam it records responsibility but does not limit access. Admins have no exam access.
public static class InstructorExamScope
{
    public static IQueryable<Exam> ManagedBy(this IQueryable<Exam> exams, IAppDbContext db, Guid instructorId) =>
        exams.Where(e => (e.SubjectId == null && e.OwnerId == instructorId)
            || (e.SubjectId != null && db.SubjectInstructors.Any(i => i.SubjectId == e.SubjectId && i.InstructorId == instructorId)));

    // The instructors to tell about an exam (for example answers waiting for marks): the course's current instructors,
    // or the owner of an exam with no course.
    public static IQueryable<Guid> InstructorsOf(IAppDbContext db, Guid examId) =>
        db.Exams.Where(e => e.Id == examId && e.SubjectId == null).Select(e => e.OwnerId)
            .Union(from e in db.Exams
                   join i in db.SubjectInstructors on e.SubjectId equals i.SubjectId
                   where e.Id == examId
                   select i.InstructorId);
}
