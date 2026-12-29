namespace Medinilla.Core.Routing;

public interface IOcppErrorVocabulary
{
    string FormatViolation { get; }

    string OccurrenceConstraintViolation { get; }
}
