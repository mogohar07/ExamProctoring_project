using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Notifications;
using ExamProctoring.Domain.Notifications;

namespace ExamProctoring.UnitTests.Notifications;

public class EmailTemplatesTests
{
    private static readonly DateTimeOffset ExpiresAt = new(2026, 12, 4, 12, 30, 0, TimeSpan.Zero);
    private const string Link = "https://exams.example.edu/reset-password?token=abc%2B123";

    [Fact]
    public void PasswordReset_ByTheOwner_KeepsTheForgotPasswordWording_AndCarriesKindAndExpiry()
    {
        var email = EmailTemplates.PasswordReset("student@example.edu", "Sara Ali", Link, 60, ExpiresAt, sentByAdmin: false);

        Assert.Equal("student@example.edu", email.To);
        Assert.Equal("Examora: reset your password", email.Subject);
        Assert.Equal(EmailKinds.PasswordReset, email.Kind);
        Assert.Equal(ExpiresAt, email.ExpiresAt);
        Assert.Contains("We received a request to reset the password", email.TextBody);
        Assert.Contains(Link, email.TextBody);
        Assert.Contains("within 60 minutes", email.TextBody);
        Assert.Contains("Hello Sara Ali,", email.TextBody);
    }

    [Fact]
    public void PasswordReset_SentByAnAdmin_SaysSo_AndHasItsOwnKind()
    {
        var email = EmailTemplates.PasswordReset("student@example.edu", "Sara Ali", Link, 60, ExpiresAt, sentByAdmin: true);

        Assert.Equal(EmailKinds.AdminPasswordReset, email.Kind);
        Assert.Contains("An Examora administrator sent you this link", email.TextBody);
        Assert.Contains("contact your administrator", email.TextBody);
        Assert.DoesNotContain("We received a request", email.TextBody);
    }

    [Fact]
    public void PasswordReset_EncodesTheNameAndLinkInTheHtmlBody()
    {
        var email = EmailTemplates.PasswordReset("x@example.edu", "<script>alert(1)</script>", Link + "&a=<b>", 30, ExpiresAt, sentByAdmin: false);

        Assert.NotNull(email.HtmlBody);
        Assert.DoesNotContain("<script>", email.HtmlBody);
        Assert.Contains("&lt;script&gt;", email.HtmlBody);
        Assert.Contains("&amp;a=&lt;b&gt;", email.HtmlBody);
    }

    [Fact]
    public void EmailMessage_ToString_NeverShowsTheBody()
    {
        var email = EmailTemplates.PasswordReset("x@example.edu", "Sara", Link, 30, ExpiresAt, sentByAdmin: false);

        var text = email.ToString();

        Assert.DoesNotContain("token", text);
        Assert.DoesNotContain(Link, text);
        Assert.DoesNotContain("x@example.edu", text);
        Assert.Contains(EmailKinds.PasswordReset, text);
    }

    [Fact]
    public void EmailMessage_DefaultsToGeneralKind_WithoutExpiry()
    {
        var email = new EmailMessage("x@example.edu", "Subject", "Body");

        Assert.Equal(EmailKinds.General, email.Kind);
        Assert.Null(email.ExpiresAt);
    }
}
