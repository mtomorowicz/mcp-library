-- The worker's latest reading of the machine with its time: {"at": …, "cpuPercent": …, "memoryTotalMb": …, "memoryUsedMb": …,
-- "gpus": [{index, uuid, name, memoryTotalMb, …}]}. No GPU visible is an empty list; NULL means that the worker never reported.
ALTER TABLE ingest_worker ADD COLUMN hardware JSONB;
