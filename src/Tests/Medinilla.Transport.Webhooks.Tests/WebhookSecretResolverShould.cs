using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Configuration;

namespace Medinilla.Transport.Webhooks.Tests;

public class WebhookSecretResolverShould
{
    [Fact]
    public void ResolveFromSecretsCaseInsensitively()
    {
        var options = new WebhookOptions();
        options.Secrets["PrimarySigningKey"] = "from-options";
        var resolver = new WebhookSecretResolver(options);

        Assert.Equal("from-options", resolver.Resolve("primarysigningkey"));
    }

    [Fact]
    public void BindSecretsCaseInsensitivelyFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Webhooks:Secrets:PrimarySigningKey"] = "bound-secret",
            })
            .Build();
        var options = new WebhookOptions();
        configuration.GetSection(WebhookOptions.SectionName).Bind(options);

        Assert.Equal("bound-secret", options.Secrets["primarysigningkey"]);
        Assert.Equal("bound-secret", new WebhookSecretResolver(options).Resolve("PRIMARYSIGNINGKEY"));
    }

    [Fact]
    public void FallBackToEnvironmentVariableWhenMissingFromSecrets()
    {
        var reference = "MissingFromSecrets_" + Guid.NewGuid().ToString("N");
        var environmentName = "MEDINILLA_WEBHOOK_SECRET_" + Normalize(reference);
        var previous = Environment.GetEnvironmentVariable(environmentName);
        Environment.SetEnvironmentVariable(environmentName, "from-environment");

        try
        {
            var resolver = new WebhookSecretResolver(new WebhookOptions());

            Assert.Equal("from-environment", resolver.Resolve(reference));
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, previous);
        }
    }

    [Fact]
    public void ThrowWhenConfiguredNowhere()
    {
        var resolver = new WebhookSecretResolver(new WebhookOptions());

        var ex = Assert.Throws<InvalidOperationException>(() => resolver.Resolve("Nowhere"));

        Assert.Contains("Webhooks:Secrets:Nowhere", ex.Message);
    }

    private static string Normalize(string reference)
    {
        var buffer = new char[reference.Length];
        for (var i = 0; i < reference.Length; i++)
        {
            var value = reference[i];
            buffer[i] = char.IsLetterOrDigit(value) ? char.ToUpperInvariant(value) : '_';
        }

        return new string(buffer);
    }
}
