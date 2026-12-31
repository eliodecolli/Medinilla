using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Comms;

namespace Medinilla.Transport.Redis.Core;

internal sealed class KeyLoginReportHandler(IChargerCredentialRotationService rotations)
{
    public async Task HandleAsync(QueuedMessageRequest request)
    {
        await rotations.PromotePendingKeyAsync(
            request.ClientIdentifier,
            request.KeyLoginReport.KeyVersion);
    }
}
