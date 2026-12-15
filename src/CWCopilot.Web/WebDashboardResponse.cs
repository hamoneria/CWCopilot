using CWCopilot.Contracts;

namespace CWCopilot.Web;

public sealed record WebDashboardResponse(
    WebStationIdentity Station,
    AgentHealthResponse Health,
    AgentStatusResponse Status,
    QsoRobotArmStatus RobotArm,
    WebControlStatus WebControl,
    OperatorHandoffSummary? Handoff,
    IReadOnlyList<WebTimelineEvent> Events,
    WebQsoStatus Qso,
    WebRobotStatus RobotSession);
