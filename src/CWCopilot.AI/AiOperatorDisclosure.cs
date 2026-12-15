using CWCopilot.Domain.Operators;

namespace CWCopilot.AI;

public sealed record AiOperatorDisclosure(
    bool ShareName = false,
    bool ShareQth = false,
    bool ShareLocator = false,
    bool ShareCountry = false,
    bool ShareCity = false)
{
    public IReadOnlyList<AiSharedFact> SelectFacts(OperatorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<AiSharedFact> facts = [];
        AddIfAllowed(facts, "name", ShareName, profile.Name);
        AddIfAllowed(facts, "qth", ShareQth, profile.Qth);
        AddIfAllowed(facts, "locator", ShareLocator, profile.Locator);
        AddIfAllowed(facts, "country", ShareCountry, profile.Country);
        AddIfAllowed(facts, "city", ShareCity, profile.City);
        return facts.AsReadOnly();
    }

    private static void AddIfAllowed(
        List<AiSharedFact> facts,
        string name,
        bool allowed,
        string? value)
    {
        if (allowed && !string.IsNullOrWhiteSpace(value))
        {
            facts.Add(new AiSharedFact(name, value));
        }
    }
}
