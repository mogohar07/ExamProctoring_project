namespace ExamProctoring.Application.Abstractions;

// What kind of client sent the current request. A request is from the web exam app when the browser's Origin header is
// one of Cors:WebExamOrigins. Native apps (Flutter) send no Origin. This is not proof (any HTTP client can set the
// header); it keeps exam-taking in the website as the product requires, and proctoring adds the stronger checks.
public interface IClientContext
{
    bool IsWebExamOrigin { get; }
}

public static class ClientKinds
{
    public const string Web = "web";
}
