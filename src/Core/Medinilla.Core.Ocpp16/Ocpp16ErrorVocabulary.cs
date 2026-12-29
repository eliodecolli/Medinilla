using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp16;

public sealed class Ocpp16ErrorVocabulary : IOcppErrorVocabulary
{
    public string FormatViolation => "FormationViolation";

    public string OccurrenceConstraintViolation => "OccurenceConstraintViolation";
}
