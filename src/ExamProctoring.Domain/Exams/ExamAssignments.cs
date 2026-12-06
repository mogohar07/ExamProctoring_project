namespace ExamProctoring.Domain.Exams;

// A student assigned to an exam directly.
public class ExamStudentAssignment
{
    public Guid ExamId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}

// A group assigned to an exam: every current member of the group may take it.
public class ExamGroupAssignment
{
    public Guid ExamId { get; set; }

    public Guid GroupId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}
