using System.Text.Json;
using Xunit;

namespace Medinilla.Core.Ocpp16.Tests;

internal static class ResponseSchemaAssertions
{
    private sealed record Schema(
        string[] Required,
        string[] Optional,
        IReadOnlyDictionary<string, string[]> Enums);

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
    };

    public static JsonElement AssertMatches(string responseName, string? payload)
    {
        var schema = Schemas[responseName];
        Assert.NotNull(payload);
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);

        var properties = root.EnumerateObject().Select(property => property.Name).ToList();
        Assert.Equal(properties.Count, properties.Distinct().Count());
        foreach (var required in schema.Required)
        {
            Assert.Contains(required, properties);
        }

        foreach (var property in properties)
        {
            Assert.True(
                schema.Required.Contains(property) || schema.Optional.Contains(property),
                $"Unexpected property '{property}' in {responseName}.");
        }

        foreach (var (field, allowedValues) in schema.Enums)
        {
            if (!root.TryGetProperty(field, out var value))
            {
                continue;
            }

            Assert.Equal(JsonValueKind.String, value.ValueKind);
            Assert.Contains(value.GetString(), allowedValues);
        }

        return root.Clone();
    }
}
