namespace BackgroundAutomationStudio.Tests;

// These suites intentionally block workers and simulate hung native calls while watching
// short, real deadlines. Racing each other's blocked thread-pool workers with the image
// stress tests can starve the watchdog instead of measuring the behavior under test.
// Keep the original deadlines and continue running unrelated suites in parallel.
[CollectionDefinition("Input and capture timing", DisableParallelization = true)]
public sealed class TimingSensitiveCollection;
