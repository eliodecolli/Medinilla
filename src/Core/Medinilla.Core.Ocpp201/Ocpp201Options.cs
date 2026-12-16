using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Ocpp201;

public sealed class Ocpp201Options
{
    public string? ConnectionString { get; set; }

    // Overrides the default Npgsql setup, e.g. for in-memory tests.
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
}
