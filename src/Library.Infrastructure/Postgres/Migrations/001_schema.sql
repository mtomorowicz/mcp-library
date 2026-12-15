CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE book (
  id            SERIAL PRIMARY KEY,
  slug          TEXT UNIQUE NOT NULL,
  title         TEXT NOT NULL,
  authors       TEXT[] NOT NULL DEFAULT '{}',
  year          INT,
  language      TEXT NOT NULL DEFAULT 'en',
  source_sha256 TEXT NOT NULL,
  embed_model   TEXT,
  chunker_ver   INT,
  indexed_at    TIMESTAMPTZ
);

CREATE TABLE chapter (
  id        SERIAL PRIMARY KEY,
  book_id   INT NOT NULL REFERENCES book ON DELETE CASCADE,
  ordinal   INT NOT NULL,
  title     TEXT NOT NULL,
  path      TEXT NOT NULL,           -- relative to <data root>/md, forward slashes
  tokens    INT NOT NULL,
  skip      BOOLEAN NOT NULL DEFAULT false,
  UNIQUE (book_id, ordinal)
);

CREATE TABLE chunk (
  id             TEXT PRIMARY KEY,   -- sha256(book, chapter, ordinal, chunker_version): a stable address
  chapter_id     INT NOT NULL REFERENCES chapter ON DELETE CASCADE,
  ordinal        INT NOT NULL,
  heading_path   TEXT NOT NULL,
  content        TEXT NOT NULL,
  tokens         INT NOT NULL,
  content_sha256 TEXT NOT NULL,      -- drives the re-index diff: same id, different hash => re-embed
  lang           REGCONFIG NOT NULL DEFAULT 'english',  -- per-book text-search config; two-argument to_tsvector is immutable
  embedding      halfvec(1024) NOT NULL,
  tsv            TSVECTOR GENERATED ALWAYS AS
                   (setweight(to_tsvector(lang, heading_path), 'A') ||
                    setweight(to_tsvector(lang, content), 'B')) STORED,
  UNIQUE (chapter_id, ordinal)
);

CREATE INDEX chunk_embedding_hnsw ON chunk
  USING hnsw (embedding halfvec_cosine_ops) WITH (m = 16, ef_construction = 128);
CREATE INDEX chunk_tsv_gin ON chunk USING gin (tsv);
CREATE INDEX chunk_chapter_ord ON chunk (chapter_id, ordinal);
