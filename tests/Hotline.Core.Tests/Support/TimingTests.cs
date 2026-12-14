namespace Hotline.Core.Tests;

/// <summary>Tests that must not share the process with others run alone, after the parallel ones: process-wide launch notes,
/// and the parse-speed bounds (which also measure thread CPU time, so other work on the PC does not count).</summary>
[CollectionDefinition(nameof(TimingTests), DisableParallelization = true)]
public sealed class TimingTests;
