namespace ExamProctoring.Infrastructure.Security;

// Where identity document images and the data protection keys are kept. Both must be outside the web root and readable
// only by the API's service account. Relative paths are resolved against the application's content root.
public sealed class IdentityDocumentOptions
{
    public const string SectionName = "IdentityDocuments";

    public string RootPath { get; set; } = "App_Data/identity-documents";

    public string KeysPath { get; set; } = "App_Data/keys";
}
