// The smoke scenario listens to the process-wide Paperoni ActivitySource.
// Concurrent model probes would contribute unrelated spans to its trace files.

[assembly: CollectionBehavior(DisableTestParallelization = true)]
