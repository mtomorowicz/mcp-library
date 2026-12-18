-- The worker's latest nvidia-smi reading with its time: {"at": …, "gpus": [{index, uuid, name, memoryTotalMb, …}]}.
-- No GPU visible is an empty list; NULL means that the worker never reported.
ALTER TABLE ingest_worker ADD COLUMN gpus JSONB;
