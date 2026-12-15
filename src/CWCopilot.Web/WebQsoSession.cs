using CWCopilot.Agent.Client;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Web;

public sealed class WebQsoSession(
    IAgentApiClient agent,
    WebEventBuffer eventBuffer) : BackgroundService
{
    private readonly object _sync = new();
    private StandardQsoAssistant? _assistant;
    private QsoSuggestion? _pending;
    private bool _enabled;
    private long _revision;
    private long _suggestionRevision;
    private string? _lastReceivedText;
    private string _receiveBuffer = string.Empty;
    private DateTimeOffset? _qsoStartedAtUtc;
    private string _explanation = "The semi-automatic assistant is disabled.";

    public WebQsoStatus GetStatus()
    {
        lock (_sync)
        {
            return CreateStatus();
        }
    }

    public async Task<WebQsoStatus> SetEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken)
    {
        if (!enabled)
        {
            lock (_sync)
            {
                _enabled = false;
                _assistant = null;
                _pending = null;
                _lastReceivedText = null;
                _receiveBuffer = string.Empty;
                _qsoStartedAtUtc = null;
                _explanation = "The semi-automatic assistant is disabled.";
                _revision++;
                return CreateStatus();
            }
        }

        AgentSettingsResponse settings = await agent.GetSettingsAsync(cancellationToken)
            .ConfigureAwait(false);
        AgentOperatorProfile profile = settings.Operator ?? throw new InvalidOperationException(
            "Configure the local operator profile first.");
        OperatorProfile domainProfile = new(
            profile.Callsign,
            profile.Name,
            profile.Qth,
            profile.Locator,
            profile.Country,
            profile.City);
        lock (_sync)
        {
            _assistant = new StandardQsoAssistant(domainProfile);
            _pending = null;
            _enabled = true;
            _lastReceivedText = null;
            _receiveBuffer = string.Empty;
            _qsoStartedAtUtc = null;
            _explanation = "Listening for CQ and addressed messages; every transmission requires confirmation.";
            _revision++;
            return CreateStatus();
        }
    }

    public WebQsoStatus PrepareCq()
    {
        lock (_sync)
        {
            StandardQsoAssistant assistant = RequireAssistant();
            _pending = assistant.PrepareOutgoingCq();
            _explanation = _pending.Explanation ?? "A general CQ call is ready.";
            _revision++;
            _suggestionRevision = _revision;
            return CreateStatus();
        }
    }

    public WebQsoStatus Reset()
    {
        lock (_sync)
        {
            StandardQsoAssistant assistant = RequireAssistant();
            assistant.Reset();
            _pending = null;
            _lastReceivedText = null;
            _receiveBuffer = string.Empty;
            _qsoStartedAtUtc = null;
            _explanation = "QSO reset; listening for the next CQ.";
            _revision++;
            return CreateStatus();
        }
    }

    public WebCompletedQso? ConfirmTransmitted(
        long? suggestionRevision,
        string transmittedText)
    {
        if (suggestionRevision is null)
        {
            return null;
        }

        lock (_sync)
        {
            if (!_enabled || _assistant is null || _pending is null ||
                suggestionRevision.Value != _suggestionRevision)
            {
                return null;
            }

            WebCompletedQso? completed =
                _pending.Kind == QsoSuggestionKind.CloseQso &&
                _qsoStartedAtUtc is DateTimeOffset startedAtUtc
                    ? new WebCompletedQso(
                        startedAtUtc,
                        _pending.RemoteCallsign,
                        _assistant.SentRst,
                        _assistant.ReceivedRst)
                    : null;
            _assistant.ConfirmSent(_pending, transmittedText);
            _pending = null;
            _receiveBuffer = string.Empty;
            _explanation = _assistant.Phase == QsoPhase.Completed
                ? "The standard QSO is complete. Reset the assistant for the next contact."
                : "Transmission confirmed; waiting for the next addressed QSO phase.";
            _revision++;
            return completed;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (WebTimelineEvent item in eventBuffer.Subscribe(stoppingToken)
                           .ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(item.DecodedText))
            {
                continue;
            }

            ProcessDecoded(item.DecodedText, item.TimestampUtc);
        }
    }

    internal void ProcessDecoded(string text, DateTimeOffset? receivedAtUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled || _assistant is null)
            {
                return;
            }

            _lastReceivedText = text;
            if (_pending is not null)
            {
                return;
            }

            _receiveBuffer = AppendFragment(_receiveBuffer, text);
            QsoSuggestion? suggestion = _assistant.ProcessReceived(_receiveBuffer);
            if (suggestion is null)
            {
                _explanation = "A fragment was received, but the next QSO phase is not clear yet.";
                _revision++;
                return;
            }

            _pending = suggestion;
            _receiveBuffer = string.Empty;
            _qsoStartedAtUtc ??= receivedAtUtc ?? DateTimeOffset.UtcNow;
            _explanation = suggestion.Explanation ?? "A reply to the received text is ready.";
            _revision++;
            _suggestionRevision = _revision;
        }
    }

    private StandardQsoAssistant RequireAssistant() =>
        _enabled && _assistant is not null
            ? _assistant
            : throw new InvalidOperationException("Enable the semi-automatic assistant first.");

    private WebQsoStatus CreateStatus() => new(
        _enabled,
        _revision,
        _assistant?.Phase ?? QsoPhase.Listening,
        _assistant?.RemoteCallsign,
        _lastReceivedText,
        _pending is null
            ? null
            : new WebQsoSuggestion(
                _suggestionRevision,
                _pending.Kind,
                _pending.Text,
                _pending.Explanation ?? _explanation),
        _explanation);

    private static string AppendFragment(string current, string fragment)
    {
        const int maximumCharacters = 600;
        string combined = string.IsNullOrWhiteSpace(current)
            ? fragment.Trim()
            : $"{current} {fragment.Trim()}";
        return combined.Length <= maximumCharacters
            ? combined
            : combined[^maximumCharacters..];
    }
}
