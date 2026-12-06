using ExamProctoring.Infrastructure.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.UnitTests.Email;

// D5: Pickup is allowed in Development only; Staging, Production and any other environment accept Smtp or Disabled.
public class EmailOptionsValidatorTests
{
    [Theory]
    [InlineData(EmailDeliveryMode.Pickup, "Development")]
    [InlineData(EmailDeliveryMode.Pickup, "development")]
    [InlineData(EmailDeliveryMode.Smtp, "Development")]
    [InlineData(EmailDeliveryMode.Disabled, "Development")]
    [InlineData(EmailDeliveryMode.Smtp, "Staging")]
    [InlineData(EmailDeliveryMode.Disabled, "Staging")]
    [InlineData(EmailDeliveryMode.Smtp, "Production")]
    [InlineData(EmailDeliveryMode.Disabled, "Production")]
    public void AllowedModes_PassValidation(EmailDeliveryMode mode, string environment)
    {
        Assert.Null(EmailOptionsValidator.ModeProblem(mode, environment));
        Assert.True(Validate(mode, environment).Succeeded);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("Testing")]
    [InlineData("")]
    public void Pickup_OutsideDevelopment_IsRejected(string environment)
    {
        var result = Validate(EmailDeliveryMode.Pickup, environment);

        Assert.True(result.Failed);
        Assert.Contains("Email:Mode Pickup is allowed only in the Development environment", result.FailureMessage);
        Assert.Contains("Use Smtp or Disabled", result.FailureMessage);
    }

    [Fact]
    public void AnUndefinedMode_IsRejected_InEveryEnvironment()
    {
        Assert.True(Validate((EmailDeliveryMode)42, "Development").Failed);
        Assert.True(Validate((EmailDeliveryMode)42, "Production").Failed);
    }

    [Fact]
    public void ThroughTheOptionsPipeline_PickupInProduction_Throws_AndInDevelopment_Binds()
    {
        var production = Options(EmailDeliveryMode.Pickup, "Production");
        var error = Assert.Throws<OptionsValidationException>(() => production.Value);
        Assert.Contains("Development environment", error.Message);

        Assert.Equal(EmailDeliveryMode.Pickup, Options(EmailDeliveryMode.Pickup, "Development").Value.Mode);
        Assert.Equal(EmailDeliveryMode.Smtp, Options(EmailDeliveryMode.Smtp, "Production").Value.Mode);
    }

    private static ValidateOptionsResult Validate(EmailDeliveryMode mode, string environment) =>
        new EmailOptionsValidator(new FakeEnvironment(environment)).Validate(null, new EmailOptions { Mode = mode });

    private static IOptions<EmailOptions> Options(EmailDeliveryMode mode, string environment)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new FakeEnvironment(environment));
        services.AddOptions<EmailOptions>().Configure(o => o.Mode = mode);
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        return services.BuildServiceProvider().GetRequiredService<IOptions<EmailOptions>>();
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ExamProctoring.UnitTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
