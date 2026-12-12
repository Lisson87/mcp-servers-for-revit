import { db } from "./db.js";

/**
 * Model survey cache. The digest is a plain JSON object produced by
 * model_survey; only the freshness metadata is stored in columns.
 */

export interface StoredDigest {
  docKey: string;
  title: string;
  path: string;
  fileMtime: number;
  capturedAt: number;
  digest: any;
}

export interface DigestInput {
  docKey: string;
  title: string;
  path: string;
  fileMtime: number;
  digest: unknown;
}

const HISTORY_LIMIT = 20;

function rowToDigest(row: any): StoredDigest {
  return {
    docKey: row.doc_key,
    title: row.title ?? "",
    path: row.path ?? "",
    fileMtime: row.file_mtime ?? 0,
    capturedAt: row.captured_at,
    digest: JSON.parse(row.digest),
  };
}

export function loadDigest(docKey: string): StoredDigest | null {
  const row = db
    .prepare(
      "SELECT doc_key, title, path, file_mtime, captured_at, digest FROM model_digests WHERE doc_key = ?"
    )
    .get(docKey) as any;

  return row ? rowToDigest(row) : null;
}

export function saveDigest(input: DigestInput): number {
  const capturedAt = Date.now();
  const json = JSON.stringify(input.digest);

  db.prepare(
    `INSERT INTO model_digests (doc_key, title, path, file_mtime, captured_at, digest)
     VALUES (?, ?, ?, ?, ?, ?)
     ON CONFLICT(doc_key) DO UPDATE SET
       title = excluded.title,
       path = excluded.path,
       file_mtime = excluded.file_mtime,
       captured_at = excluded.captured_at,
       digest = excluded.digest`
  ).run(input.docKey, input.title, input.path, input.fileMtime, capturedAt, json);

  db.prepare(
    "INSERT INTO model_digest_history (doc_key, captured_at, digest) VALUES (?, ?, ?)"
  ).run(input.docKey, capturedAt, json);

  db.prepare(
    `DELETE FROM model_digest_history
     WHERE doc_key = ?
       AND id NOT IN (
         SELECT id FROM model_digest_history
         WHERE doc_key = ?
         ORDER BY captured_at DESC
         LIMIT ${HISTORY_LIMIT}
       )`
  ).run(input.docKey, input.docKey);

  return capturedAt;
}

export function loadDigestAtOrBefore(docKey: string, timestamp: number): StoredDigest | null {
  const row = db
    .prepare(
      `SELECT doc_key, ? AS title, '' AS path, 0 AS file_mtime, captured_at, digest
       FROM model_digest_history
       WHERE doc_key = ? AND captured_at <= ?
       ORDER BY captured_at DESC
       LIMIT 1`
    )
    .get(docKey, docKey, timestamp) as any;

  return row ? rowToDigest(row) : null;
}
