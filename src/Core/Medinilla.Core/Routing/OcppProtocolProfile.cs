namespace Medinilla.Core.Routing;

public sealed record OcppProtocolProfile(
    string Name,
    IOcppErrorVocabulary Errors,
    bool ReplyToUnknownMessageType);
