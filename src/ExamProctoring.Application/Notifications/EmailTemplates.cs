using System.Net;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Notifications;

namespace ExamProctoring.Application.Notifications;

// The text of every email the API sends, in one place. Each email has a plain text body and an HTML body; every value
// placed in the HTML is encoded. Links are one-time links. The only email with a password is the imported student's
// account email when StudentAccounts:InitialPassword is NationalId (TL-B); like every body, it is stored encrypted in
// the outbox and erased once sent.
public static class EmailTemplates
{
    // A password reset link, asked for by the account owner (forgot password) or sent by an Admin.
    public static EmailMessage PasswordReset(
        string to, string fullName, string link, int validMinutes, DateTimeOffset expiresAt, bool sentByAdmin)
    {
        var why = sentByAdmin
            ? "An Examora administrator sent you this link so that you can choose a new password for your account."
            : "We received a request to reset the password of your Examora account.";
        var ignore = sentByAdmin
            ? "If you did not expect this, contact your administrator. Your password stays the same until you use the link."
            : "If you did not ask for this, ignore this email; your password stays the same.";

        return new EmailMessage(
            to,
            "Examora: reset your password",
            $"""
            Hello {fullName},

            {why}
            Open this link within {validMinutes} minutes to choose a new password:

            {link}

            {ignore}
            """,
            $"""
            <p>Hello {WebUtility.HtmlEncode(fullName)},</p>
            <p>{WebUtility.HtmlEncode(why)}
            Open this link within {validMinutes} minutes to choose a new password:</p>
            <p><a href="{WebUtility.HtmlEncode(link)}">Reset my password</a></p>
            <p>{WebUtility.HtmlEncode(ignore)}</p>
            """,
            sentByAdmin ? EmailKinds.AdminPasswordReset : EmailKinds.PasswordReset,
            expiresAt);
    }

    // The single-use activation link of a new instructor account (TL-A). The account has no password until the link is used.
    public static EmailMessage InstructorActivation(string to, string fullName, string link, int validHours, DateTimeOffset expiresAt)
    {
        const string why = "An Examora administrator created an instructor account for you.";
        const string ignore = "If you did not expect this, ignore this email and contact your administrator. The account cannot be used until the link is opened.";

        return new EmailMessage(
            to,
            "Examora: activate your instructor account",
            $"""
            Hello {fullName},

            {why}
            Open this link within {validHours} hours to choose your password and activate the account:

            {link}

            You will sign in with this email address ({to}) and the password you choose.
            {ignore}
            """,
            $"""
            <p>Hello {WebUtility.HtmlEncode(fullName)},</p>
            <p>{WebUtility.HtmlEncode(why)}
            Open this link within {validHours} hours to choose your password and activate the account:</p>
            <p><a href="{WebUtility.HtmlEncode(link)}">Activate my account</a></p>
            <p>You will sign in with this email address ({WebUtility.HtmlEncode(to)}) and the password you choose.</p>
            <p>{WebUtility.HtmlEncode(ignore)}</p>
            """,
            EmailKinds.InstructorActivation,
            expiresAt);
    }

    // The single-use activation link of a new student account (StudentAccounts:InitialPassword = ActivationLink).
    public static EmailMessage StudentActivation(string to, string fullName, string link, int validHours, DateTimeOffset expiresAt)
    {
        const string why = "Your university created an Examora student account for you.";
        const string ignore = "If you did not expect this, ignore this email and contact your university. The account cannot be used until the link is opened.";

        return new EmailMessage(
            to,
            "Examora: activate your student account",
            $"""
            Hello {fullName},

            {why}
            Open this link within {validHours} hours to choose your password and activate the account:

            {link}

            You will sign in with this email address ({to}) and the password you choose.
            {ignore}
            """,
            $"""
            <p>Hello {WebUtility.HtmlEncode(fullName)},</p>
            <p>{WebUtility.HtmlEncode(why)}
            Open this link within {validHours} hours to choose your password and activate the account:</p>
            <p><a href="{WebUtility.HtmlEncode(link)}">Activate my account</a></p>
            <p>You will sign in with this email address ({WebUtility.HtmlEncode(to)}) and the password you choose.</p>
            <p>{WebUtility.HtmlEncode(ignore)}</p>
            """,
            EmailKinds.StudentActivation,
            expiresAt);
    }

    // TL-B: a new imported student's account email, with the university email (the username) and the initial password,
    // which is the student's National ID until they change it.
    public static EmailMessage StudentAccountCreated(string to, string fullName, string initialPassword)
    {
        const string why = "Your university created an Examora student account for you.";
        const string advice = "Change this password after you sign in (Account, then Change password). Do not share it, and delete this email once you have changed it.";

        return new EmailMessage(
            to,
            "Examora: your student account",
            $"""
            Hello {fullName},

            {why}

            Username: {to}
            Initial password: {initialPassword} (your National ID number)

            {advice}
            """,
            $"""
            <p>Hello {WebUtility.HtmlEncode(fullName)},</p>
            <p>{WebUtility.HtmlEncode(why)}</p>
            <p>Username: {WebUtility.HtmlEncode(to)}<br>
            Initial password: {WebUtility.HtmlEncode(initialPassword)} (your National ID number)</p>
            <p>{WebUtility.HtmlEncode(advice)}</p>
            """,
            EmailKinds.StudentAccountCreated,
            null);
    }

    // U-9: confirms that a self-registered student owns their email, so an import may later link the account.
    public static EmailMessage EmailConfirmation(string to, string fullName, string link, int validHours, DateTimeOffset expiresAt)
    {
        const string why = "Please confirm that this email address belongs to your Examora account.";
        const string ignore = "If you did not create an Examora account, ignore this email.";

        return new EmailMessage(
            to,
            "Examora: confirm your email address",
            $"""
            Hello {fullName},

            {why}
            Open this link within {validHours} hours:

            {link}

            {ignore}
            """,
            $"""
            <p>Hello {WebUtility.HtmlEncode(fullName)},</p>
            <p>{WebUtility.HtmlEncode(why)}
            Open this link within {validHours} hours:</p>
            <p><a href="{WebUtility.HtmlEncode(link)}">Confirm my email</a></p>
            <p>{WebUtility.HtmlEncode(ignore)}</p>
            """,
            EmailKinds.EmailConfirmation,
            expiresAt);
    }
}
