-- Book-level catalogue data for routing: publisher description from the OPF, a generated summary with tags, and its embedding.
ALTER TABLE book ADD COLUMN description TEXT;
ALTER TABLE book ADD COLUMN summary TEXT;
ALTER TABLE book ADD COLUMN tags TEXT[] NOT NULL DEFAULT '{}';
ALTER TABLE book ADD COLUMN summary_embedding halfvec(1024);
ALTER TABLE book ADD COLUMN summary_embed_model TEXT;

CREATE INDEX book_tags_gin ON book USING gin (tags);
