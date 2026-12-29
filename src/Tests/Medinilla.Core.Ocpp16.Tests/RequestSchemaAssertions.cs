using System.Text.Json;
using Xunit;

namespace Medinilla.Core.Ocpp16.Tests;

internal static class RequestSchemaAssertions
{
    private sealed record Schema(
        string[] Required,
        string[] Optional,
        IReadOnlyDictionary<string, string[]> Enums);

    private static readonly Dictionary<string, Schema> Schemas = new()
    {
        ["RemoteStartTransaction"] = new(
            Required: ["idTag"],
            Optional: ["connectorId", "chargingProfile"],
            Enums: new Dictionary<string, string[]>()),
        ["RemoteStopTransaction"] = new(
            Required: ["transactionId"],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["Reset"] = new(
            Required: ["type"],
            Optional: [],
            Enums: new Dictionary<string, string[]>
            {
                ["type"] = ["Hard", "Soft"],
            }),
    };

    public static JsonElement AssertMatches(string requestName, string payload)
    {
        var schema = Schemas[requestName];
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        AssertSchema(requestName, schema, root);
        return root.Clone();
    }

    private static void AssertSchema(string name, Schema schema, JsonElement node)
    {
        Assert.Equal(JsonValueKind.Object, node.ValueKind);

        var properties = node.EnumerateObject().Select(property => property.Name).ToList();
        Assert.Equal(properties.Count, properties.Distinct().Count());
        foreach (var required in schema.Required)
        {
            Assert.Contains(required, properties);
        }

        foreach (var property in properties)
        {
            Assert.True(
                schema.Required.Contains(property) || schema.Optional.Contains(property),
                $"Unexpected property '{property}' in {name}.");
        }

        foreach (var (field, allowedValues) in schema.Enums)
        {
            if (!node.TryGetProperty(field, out var value))
            {
                continue;
            }

            Assert.Equal(JsonValueKind.String, value.ValueKind);
            Assert.Contains(value.GetString(), allowedValues);
        }
    }
}
