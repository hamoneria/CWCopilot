namespace CWCopilot.Domain.Radio;

public sealed record CwBandRecommendation(
    string Name,
    RadioFrequency BandStart,
    RadioFrequency BandEnd,
    RadioFrequency CwStart,
    RadioFrequency CwEnd,
    RadioFrequency SuggestedFrequency,
    string PlanId)
{
    public bool Contains(RadioFrequency frequency) =>
        frequency >= BandStart && frequency <= BandEnd;
}
