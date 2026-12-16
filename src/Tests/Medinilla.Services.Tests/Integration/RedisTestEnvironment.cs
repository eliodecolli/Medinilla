namespace Medinilla.Services.Tests.Integration;

internal static class RedisTestEnvironment
{
    public static string? RedisUri
    {
        get
        {
            var uri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");
            if (!string.IsNullOrWhiteSpace(uri))
            {
                return uri;
            }

            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("MEDINILLA_REDIS_TEST_URI must be set in CI");
            }

            return null;
        }
    }
}
