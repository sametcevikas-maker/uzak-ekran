using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Tests that measure against the wall clock. xUnit runs this collection after the parallel ones,
/// with nothing else running, so CPU-heavy tests in other classes cannot skew their timing.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealTimeCollection
{
    public const string Name = "Real time (not parallel)";
}
