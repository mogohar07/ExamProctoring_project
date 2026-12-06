namespace ExamProctoring.Domain.Academics;

// A subject (course) such as "Databases". Admins manage subjects; instructors teach them and students are enrolled in
// them. An exam may belong to one subject. An archived subject keeps its members, exams and results, but takes no new
// members, exams or imports until it is restored.
public class Subject
{
    public const int NameMaxLength = 150;
    public const int CodeMaxLength = 30;
    public const int DescriptionMaxLength = 1000;
    public const int AcademicYearMaxLength = 20;
    public const int SemesterMaxLength = 30;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    // Optional short code such as "CS301"; unique when present.
    public string? Code { get; set; }

    public string? Description { get; set; }

    // Free text such as "2026/2027" and "Fall" (no fixed format is required yet).
    public string? AcademicYear { get; set; }

    public string? Semester { get; set; }

    public SubjectStatus Status { get; set; } = SubjectStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    // The last change to the subject's details or status (the creation time until then).
    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    // The responsible instructor (TL-C), always one of the subject's instructors (SubjectInstructors). Every other
    // instructor of the subject is a co-instructor (Q8). Null only for a subject with no instructor, or for one that had
    // several instructors before this column existed, until an Admin chooses.
    public Guid? ResponsibleInstructorId { get; set; }
}

public enum SubjectStatus
{
    Active,
    Archived
}

// An instructor who teaches a subject: the responsible instructor or a co-instructor (Q8). Every instructor of a subject
// may manage the subject's exams and results; removing the row removes that access (Q17).
public class SubjectInstructor
{
    public Guid SubjectId { get; set; }

    public Guid InstructorId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}

// A student enrolled in a subject.
public class SubjectStudent
{
    public Guid SubjectId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    // Phase 11. Every enrollment today is Active; removing a student still deletes the row. The column lets later
    // phases keep a withdrawn enrollment without deleting history.
    public EnrollmentStatus Status { get; set; } = EnrollmentStatus.Active;

    // The import that created this enrollment, or null when an Admin added the student by hand. No foreign key: import
    // history is kept for the record and never decides access.
    public Guid? ImportBatchId { get; set; }
}

public enum EnrollmentStatus
{
    Active,
    Withdrawn
}

// A group (class/section) of students, optionally of one subject. Admins create groups and assign instructors; an assigned
// instructor manages the group's students.
public class StudyGroup
{
    public const int NameMaxLength = 150;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public Guid? SubjectId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class GroupInstructor
{
    public Guid GroupId { get; set; }

    public Guid InstructorId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}

public class GroupStudent
{
    public Guid GroupId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}
