using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.Exams;

// GET /api/exams?status=&page=&pageSize= (D29). Every value is optional; a missing one means no filter or the
// default. Status names match in any letter case.
public sealed record ExamListQuery(string? Status, int? Page, int? PageSize)
{
    public const int DefaultPageSize = 10;
    public const int MaxPageSize = 100;

    // The status name as clients see it (Draft, Published, Cancelled, Finished), or null when the value is none of them.
    internal static string? ParseStatus(string value) =>
        ExamDisplayStatus.All.FirstOrDefault(status => string.Equals(status, value, StringComparison.OrdinalIgnoreCase));
}
