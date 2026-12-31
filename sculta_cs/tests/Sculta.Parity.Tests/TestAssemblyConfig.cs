// Metrics and binary hashes are timing-sensitive; serialize this suite.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
