using CWCopilot.Domain.Radio;

namespace CWCopilot.Agent;

internal static partial class AgentLogMessages
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "IC-7100 CAT session connected: {FrequencyHz} Hz, mode {Mode}.")]
    public static partial void RadioConnected(
        ILogger logger,
        long? frequencyHz,
        string? mode);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Information,
        Message = "IC-7100 CAT session disconnected.")]
    public static partial void RadioDisconnected(ILogger logger);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Warning,
        Message = "IC-7100 CAT session fault: {PublicError}")]
    public static partial void RadioFault(ILogger logger, string publicError);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Information,
        Message = "IC-7100 receiver configured: {FrequencyHz} Hz, mode {Mode}, SQL {SquelchLevel}.")]
    public static partial void ReceiverConfigured(
        ILogger logger,
        long frequencyHz,
        RadioMode mode,
        int squelchLevel);

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Information,
        Message = "IC-7100 receiver state restored.")]
    public static partial void ReceiverRestored(ILogger logger);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "IC-7100 receiver restore failed.")]
    public static partial void ReceiverRestoreFailed(ILogger logger);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Information,
        Message = "IC-7100 manual CW completed: {CharacterCount} characters at {WordsPerMinute} WPM; restore {RestoreSucceeded}.")]
    public static partial void ManualCwCompleted(
        ILogger logger,
        int characterCount,
        int wordsPerMinute,
        bool restoreSucceeded);

    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Information,
        Message = "IC-7100 QSO-robot CW completed: {CharacterCount} characters at {WordsPerMinute} WPM; restore {RestoreSucceeded}.")]
    public static partial void RobotCwCompleted(
        ILogger logger,
        int characterCount,
        int wordsPerMinute,
        bool restoreSucceeded);

    [LoggerMessage(
        EventId = 1009,
        Level = LogLevel.Information,
        Message = "IC-7100 {TransmissionKind} CW stopped: {CharacterCount} planned characters at {WordsPerMinute} WPM; restore {RestoreSucceeded}.")]
    public static partial void CwCancelled(
        ILogger logger,
        string transmissionKind,
        int characterCount,
        int wordsPerMinute,
        bool restoreSucceeded);

    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Information,
        Message = "CW audio monitor started on configured input {InputDisplayName}.")]
    public static partial void AudioStarted(ILogger logger, string inputDisplayName);

    [LoggerMessage(
        EventId = 2002,
        Level = LogLevel.Information,
        Message = "CW audio monitor stopped.")]
    public static partial void AudioStopped(ILogger logger);

    [LoggerMessage(
        EventId = 2003,
        Level = LogLevel.Information,
        Message = "CW decoded: {Text}; tone {ToneFrequencyHz:F1} Hz; speed {WordsPerMinute:F1} WPM.")]
    public static partial void CwDecoded(
        ILogger logger,
        string text,
        double toneFrequencyHz,
        double wordsPerMinute);

    [LoggerMessage(
        EventId = 2004,
        Level = LogLevel.Warning,
        Message = "CW audio monitor fault: {PublicError}")]
    public static partial void AudioFault(ILogger logger, string publicError);

    [LoggerMessage(
        EventId = 2005,
        Level = LogLevel.Information,
        Message = "CW audio heartbeat: RMS {SignalRmsDbfs:F1} dBFS, peak {SignalPeakDbfs:F1} dBFS.")]
    public static partial void AudioHeartbeat(
        ILogger logger,
        double signalRmsDbfs,
        double signalPeakDbfs);

    [LoggerMessage(
        EventId = 2006,
        Level = LogLevel.Information,
        Message = "CW detector heartbeat: windows {WindowsAnalyzed}, stable-tone {StableToneWindows}, keyed-envelope {KeyedEnvelopeWindows}, decoded-candidate {DecodedCandidateWindows}, max SNR {MaximumToneSnrDb:F1} dB, max stable {MaximumStableToneFraction:P0}, max contrast {MaximumEnvelopeContrastDb:F1} dB.")]
    public static partial void AudioDecoderHeartbeat(
        ILogger logger,
        int windowsAnalyzed,
        int stableToneWindows,
        int keyedEnvelopeWindows,
        int decodedCandidateWindows,
        double maximumToneSnrDb,
        double maximumStableToneFraction,
        double maximumEnvelopeContrastDb);

    [LoggerMessage(
        EventId = 3001,
        Level = LogLevel.Information,
        Message = "Hardware shutdown completed: audio stopped, receiver restored, CAT released.")]
    public static partial void HardwareShutdownCompleted(ILogger logger);

    [LoggerMessage(
        EventId = 3002,
        Level = LogLevel.Information,
        Message = "Emergency STOP audit: source {Source}; audio stopped {AudioStopped}; radio safe {RadioSafe}; safe RX confirmed {SafeRxConfirmed}.")]
    public static partial void EmergencyStopAudit(
        ILogger logger,
        string source,
        bool audioStopped,
        bool radioSafe,
        bool safeRxConfirmed);
}
