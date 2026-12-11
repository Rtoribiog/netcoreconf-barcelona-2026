using System;

namespace Monitoring;

public interface IDemo
{
    string Name { get; }
    Task RunAsync(CancellationToken ct);
}
