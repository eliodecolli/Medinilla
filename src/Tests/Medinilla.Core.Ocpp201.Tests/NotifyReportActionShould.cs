using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp201.Tests;

public class NotifyReportActionShould
{
    private readonly Mock<IChargerConfigService> _service = new();

    [Fact]
    public async Task DelegateAnOmittedFinalReportToIngestionAsEmptyData()
    {
        _service.Setup(s => s.IngestReport(
                "station-1",
                7,
                0,
                false,
                It.Is<IEnumerable<ReportData>>(data => !data.Any())))
            .ReturnsAsync(ReportNotificationIngestionResult.Ok);

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.True(result.ReturnToCS);
        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        Assert.NotNull(result.Result.As<NotifyReportResponse>());
        _service.Verify(s => s.IngestReport(
            "station-1",
            7,
            0,
            false,
            It.Is<IEnumerable<ReportData>>(data => !data.Any())), Times.Once);
    }

    [Fact]
    public async Task UseProfileOccurrenceConstraintErrorCodeForInvalidSeqNo()
    {
        _service.Setup(s => s.IngestReport(
                It.IsAny<string>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<bool>(),
                It.IsAny<IEnumerable<ReportData>>()))
            .ReturnsAsync(ReportNotificationIngestionResult.InvalidSeqNo);

        var result = await CreateAction("OccurenceConstraintViolation").Execute(CreateCall(), "station-1");

        Assert.NotNull(result.Error);
        Assert.Equal("OccurenceConstraintViolation", result.Error.ErrorCode);
    }

    private NotifyReportAction CreateAction(string occurrenceConstraintViolation = "OccurrenceConstraintViolation") =>
        new(
            NullLogger<NotifyReportAction>.Instance,
            _service.Object,
            new OcppProtocolProfile(
                "test",
                new TestErrorVocabulary(occurrenceConstraintViolation),
                ReplyToUnknownMessageType: true));

    private sealed class TestErrorVocabulary(string occurrenceConstraintViolation) : IOcppErrorVocabulary
    {
        public string FormatViolation => "FormatViolation";
        public string OccurrenceConstraintViolation { get; } = occurrenceConstraintViolation;
    }

    private static OcppCallRequest CreateCall()
    {
        var request = new NotifyReportRequest
        {
            RequestId = 7,
            SeqNo = 0,
            GeneratedAt = new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc),
            Tbc = null,
            ReportData = null,
        };

        return new OcppCallRequest(
            "message-1",
            OcppActionNames.NotifyReport,
            OcppPayloadSerializer.SerializePayload(request));
    }
}
