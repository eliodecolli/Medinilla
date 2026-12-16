using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class AuthorizeResponse
{
    public AuthorizeCertificateStatus? CertificateStatus { get; set; }

    public IdTokenInfo IdTokenInfo { get; set; }
}
