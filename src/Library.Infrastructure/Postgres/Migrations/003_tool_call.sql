-- Every MCP tool call and every initialize handshake, so usage can be studied across container restarts.
-- session_key is the Mcp-Session-Id when the transport issues one, otherwise a hash of the client address and user agent;
-- an initialize row marks the start of a session for that key.
CREATE TABLE tool_call (
    id             BIGSERIAL PRIMARY KEY,
    at             TIMESTAMPTZ NOT NULL,
    session_key    TEXT NOT NULL,
    client_name    TEXT,
    client_version TEXT,
    tool           TEXT NOT NULL,
    arguments      JSONB NOT NULL DEFAULT '{}',
    result_size    INTEGER,
    books_matched  JSONB,
    latency_ms     INTEGER NOT NULL,
    error          BOOLEAN NOT NULL DEFAULT false
);

CREATE INDEX tool_call_at ON tool_call (at);
CREATE INDEX tool_call_session ON tool_call (session_key, at);
