namespace Medinilla.Persistence.Tests;

internal static class PostgresTestEnvironment
{
    public static string? ConnectionString
    {
        get
        {
            var connectionString = Environment.GetEnvironmentVariable("MEDINILLA_POSTGRES_TEST_URI");
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                return connectionString;
            }

            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("MEDINILLA_POSTGRES_TEST_URI must be set in CI");
            }

            return null;
        }
    }
}
