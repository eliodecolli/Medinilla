using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class GetBaseReportRequest
{
    public int RequestId { get; set; }

    public ReportBaseEnum ReportBase { get; set; }
}
