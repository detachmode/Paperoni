// Each daemon scenario launches its own worker. Bound parallelism on large CI hosts.

[assembly: CollectionBehavior(MaxParallelThreads = 2)]
