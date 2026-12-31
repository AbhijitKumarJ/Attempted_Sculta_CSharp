// The fuzz suite deliberately runs large deterministic workloads and a
// wall-clock latency gate. Serializing collections keeps the measurements
// and the per-chain watchdogs stable on CI machines.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
