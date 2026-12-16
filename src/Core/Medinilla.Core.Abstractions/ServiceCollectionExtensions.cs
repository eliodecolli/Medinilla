using Medinilla.Core.Abstractions.Interfaces;
using Medinilla.Core.Abstractions.Tokenizer;
using Medinilla.Core.Abstractions.Tokenizer.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Abstractions;

public static class ServiceCollectionExtensions
{
    public static void AddOcppJson(this IServiceCollection services)
    {
        services.AddScoped<ITokenizer, OcppMessageTokenizerJson>();
        services.AddScoped<IOcppMessageParser, OcppMessageParser>();
    }
}
