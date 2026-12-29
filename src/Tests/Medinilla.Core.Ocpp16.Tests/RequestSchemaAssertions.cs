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
        ["GetConfiguration"] = new(
            Required: [],
            Optional: ["key"],
            Enums: new Dictionary<string, string[]>()),
        ["ChangeConfiguration"] = new(
            Required: ["key", "value"],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["UnlockConnector"] = new(
            Required: ["connectorId"],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["ChangeAvailability"] = new(
            Required: ["connectorId", "type"],
            Optional: [],
            Enums: new Dictionary<string, string[]>
            {
                ["type"] = ["Inoperative", "Operative"],
            }),
        ["ClearCache"] = new(
            Required: [],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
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

        if (name == "GetConfiguration" && node.TryGetProperty("key", out var keys))
        {
            Assert.Equal(JsonValueKind.Array, keys.ValueKind);
            Assert.All(keys.EnumerateArray(), key =>
            {
                Assert.Equal(JsonValueKind.String, key.ValueKind);
                Assert.True(key.GetString()!.Length <= 50);
            });
        }
        else if (name == "ChangeConfiguration")
        {
            Assert.True(node.GetProperty("key").GetString()!.Length <= 50);
            Assert.True(node.GetProperty("value").GetString()!.Length <= 500);
        }
    }
}
