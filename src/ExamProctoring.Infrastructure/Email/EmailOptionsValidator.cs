using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Email;

// Decision D5 (5 December 2026): Pickup mode writes every email, with its one-time links, as a file on the server's disk,
// so it is allowed in the Development environment only. In Staging, Production and any other environment only Smtp or
// Disabled is accepted, and the API refuses to start otherwise (the check runs on start, with ValidateOnStart).
public sealed class EmailOptionsValidator(IHostEnvironment environment) : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options) =>
        ModeProblem(options.Mode, environment.EnvironmentName) is { } problem
            ? ValidateOptionsResult.Fail(problem)
            : ValidateOptionsResult.Success;

    // Null when the mode is allowed in the environment, otherwise the reason (no setting value other than the names).
    public static string? ModeProblem(EmailDeliveryMode mode, string? environmentName)
    {
        var development = string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);
        return mode switch
        {
            EmailDeliveryMode.Disabled or EmailDeliveryMode.Smtp => null,
            EmailDeliveryMode.Pickup when development => null,
            EmailDeliveryMode.Pickup =>
                $"Email:Mode Pickup is allowed only in the Development environment (this is '{environmentName}'). Use Smtp or Disabled.",
            _ => "Email:Mode must be Disabled, Pickup (Development only) or Smtp.",
        };
    }
}
