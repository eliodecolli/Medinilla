using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201;

public sealed class Ocpp201ErrorVocabulary : IOcppErrorVocabulary
{
    public string FormatViolation => "FormatViolation";

    public string OccurrenceConstraintViolation => "OccurrenceConstraintViolation";
}
