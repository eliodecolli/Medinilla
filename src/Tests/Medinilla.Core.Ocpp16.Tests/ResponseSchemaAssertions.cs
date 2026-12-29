using System.Text.Json;
using Xunit;

namespace Medinilla.Core.Ocpp16.Tests;

internal static class ResponseSchemaAssertions
{
    private sealed record Schema(
        string[] Required,
        string[] Optional,
        IReadOnlyDictionary<string, string[]> Enums,
        IReadOnlyDictionary<string, Schema>? Nested = null);

    private static readonly string[] AuthorizeStatuses =
        ["Accepted", "Blocked", "Expired", "Invalid", "ConcurrentTx"];

    private static readonly Schema IdTagInfoSchema = new(
        Required: ["status"],
        Optional: ["expiryDate", "parentIdTag"],
        Enums: new Dictionary<string, string[]>
        {
            ["status"] = AuthorizeStatuses,
        });

    private static readonly Dictionary<string, Schema> Schemas = new()
    {
        ["BootNotificationResponse"] = new(
            Required: ["status", "currentTime", "interval"],
            Optional: [],
            Enums: new Dictionary<string, string[]>
            {
                ["status"] = ["Accepted", "Pending", "Rejected"],
            }),
        ["HeartbeatResponse"] = new(
            Required: ["currentTime"],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["StatusNotificationResponse"] = new(
            Required: [],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["DataTransferResponse"] = new(
            Required: ["status"],
            Optional: ["data"],
            Enums: new Dictionary<string, string[]>
            {
                ["status"] = ["Accepted", "Rejected", "UnknownMessageId", "UnknownVendorId"],
            }),
        ["AuthorizeResponse"] = new(
            Required: ["idTagInfo"],
            Optional: [],
            Enums: new Dictionary<string, string[]>(),
            Nested: new Dictionary<string, Schema>
            {
                ["idTagInfo"] = IdTagInfoSchema,
            }),
        ["StartTransactionResponse"] = new(
            Required: ["idTagInfo", "transactionId"],
            Optional: [],
            Enums: new Dictionary<string, string[]>(),
            Nested: new Dictionary<string, Schema>
            {
                ["idTagInfo"] = IdTagInfoSchema,
            }),
        ["MeterValuesResponse"] = new(
            Required: [],
            Optional: [],
            Enums: new Dictionary<string, string[]>()),
        ["StopTransactionResponse"] = new(
            Required: [],
            Optional: ["idTagInfo"],
            Enums: new Dictionary<string, string[]>(),
            Nested: new Dictionary<string, Schema>
            {
                ["idTagInfo"] = IdTagInfoSchema,
            }),
    };

    public static JsonElement AssertMatches(string responseName, string? payload)
    {
        var schema = Schemas[responseName];
        Assert.NotNull(payload);
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        AssertSchema(responseName, schema, root);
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

        if (schema.Nested is not null)
        {
            foreach (var (field, nestedSchema) in schema.Nested)
            {
                if (node.TryGetProperty(field, out var nested))
                {
                    AssertSchema($"{name}.{field}", nestedSchema, nested);
                }
            }
        }
    }
}
