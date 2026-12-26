PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 5000;
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS workspaces (
    alias TEXT PRIMARY KEY NOT NULL,
    root_path TEXT NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    policy TEXT NOT NULL DEFAULT 'AskApprove' CHECK (policy IN ('AskApprove', 'ReadOnly')),
    auto_approve_override TEXT NOT NULL DEFAULT 'FollowGlobal' CHECK (auto_approve_override IN ('FollowGlobal', 'AlwaysAsk', 'Safe')),
    protected_branches_json TEXT NOT NULL DEFAULT '["main","master","production"]',
    created_utc TEXT NOT NULL,
    updated_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS audit_entries (
    id TEXT PRIMARY KEY NOT NULL,
    timestamp_utc TEXT NOT NULL,
    request_id TEXT NOT NULL,
    tool TEXT NOT NULL,
    workspace TEXT NOT NULL,
    decision TEXT NOT NULL CHECK (decision IN ('ALLOWED','APPROVED','SESSION','AUTO','REJECTED','BLOCKED')),
    gate INTEGER NOT NULL CHECK (gate BETWEEN 1 AND 5),
    error_code TEXT NULL,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    summary TEXT NOT NULL,
    details_json TEXT NOT NULL,
    raw_bytes INTEGER NOT NULL DEFAULT 0,
    returned_bytes INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS ix_audit_entries_timestamp ON audit_entries (timestamp_utc DESC);
CREATE INDEX IF NOT EXISTS ix_audit_entries_workspace_ts ON audit_entries (workspace, timestamp_utc DESC);
CREATE INDEX IF NOT EXISTS ix_audit_entries_decision_ts ON audit_entries (decision, timestamp_utc DESC);
