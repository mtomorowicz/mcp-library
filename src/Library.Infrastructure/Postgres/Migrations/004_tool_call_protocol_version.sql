-- The MCP protocol revision each call was made under: from the request's _meta on 2026-07-28 clients, from the
-- MCP-Protocol-Version header or the session's initialize handshake otherwise. NULL when none of those said.
ALTER TABLE tool_call ADD COLUMN protocol_version TEXT;
