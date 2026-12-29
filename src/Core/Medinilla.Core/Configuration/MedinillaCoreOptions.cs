using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Configuration;

public sealed class MedinillaCoreOptions
{
    public string? ConnectionString { get; set; }

    // Overrides the default Npgsql setup, e.g. for in-memory tests.
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
}
