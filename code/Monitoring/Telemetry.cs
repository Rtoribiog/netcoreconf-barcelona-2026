using System.Diagnostics;

namespace Monitoring;

public static class Telemetry
{
    public const string ActivitySourceName = "RocketMind.Monitoring.Demos";
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
