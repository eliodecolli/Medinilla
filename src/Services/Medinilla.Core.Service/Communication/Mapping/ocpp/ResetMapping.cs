using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Service.Communication.Mapping;

public partial class MedinillaMapping
{
    public static ResetRequest MapReset(Medinilla.Adapters.Grpc.Contracts.Service.ResetRequest request)
    {
        return new ResetRequest
        {
            Type = request.Type switch
            {
                ResetType.Immediate => ResetEnum.Immediate,
                ResetType.OnIdle => ResetEnum.OnIdle,
                _ => ResetEnum.Immediate,
            },
            EvseId = request.HasEvseId ? request.EvseId : null,
        };
    }
}
