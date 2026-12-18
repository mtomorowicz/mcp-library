-- Work for `ingest worker`. A job can be queued by hand: INSERT INTO ingest_job (kind, payload) VALUES ('add', '{"files": ["book.epub"]}')
CREATE TABLE ingest_job (
    id           BIGSERIAL PRIMARY KEY,
    kind         TEXT NOT NULL CHECK (kind IN ('add', 'remove')),
    payload      JSONB NOT NULL,       -- add: files (names in raw/), overrides, force; remove: slug
    status       TEXT NOT NULL DEFAULT 'queued' CHECK (status IN ('queued', 'running', 'succeeded', 'partial', 'failed')),
    created_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    started_at   TIMESTAMPTZ,
    finished_at  TIMESTAMPTZ,
    heartbeat_at TIMESTAMPTZ,
    progress     JSONB,
    report       JSONB                 -- one entry per book: added, unchanged, duplicate, needsMetadata, failed, removed
);

CREATE INDEX ingest_job_open ON ingest_job (id) WHERE status IN ('queued', 'running');

-- One row: an idle worker has no job whose heartbeat would show that it is alive.
CREATE TABLE ingest_worker (
    id           INT PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    version      TEXT NOT NULL,
    started_at   TIMESTAMPTZ NOT NULL,
    heartbeat_at TIMESTAMPTZ NOT NULL
);
