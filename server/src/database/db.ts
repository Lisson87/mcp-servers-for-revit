import Database from 'better-sqlite3';
import * as fs from 'fs';
import * as os from 'os';
import { join } from 'path';
import { fileURLToPath } from 'url';
import { dirname } from 'path';

const __filename = fileURLToPath(import.meta.url);
const __dirname = dirname(__filename);

// Database lives in the per-user application data directory. The package
// directory may be read-only when the server is installed through npx/npm.
const DATA_DIR = join(process.env.APPDATA || join(os.homedir(), '.config'), 'revit_mcp_plugin');
fs.mkdirSync(DATA_DIR, { recursive: true });

const DB_PATH = join(DATA_DIR, 'revit-data.db');
const LEGACY_DB_PATH = join(__dirname, '..', '..', 'revit-data.db');

if (!fs.existsSync(DB_PATH) && fs.existsSync(LEGACY_DB_PATH)) {
  try {
    fs.copyFileSync(LEGACY_DB_PATH, DB_PATH);
  } catch {
    // ignore migration errors; a new database will be created
  }
}

// Initialize database connection
export const db = new Database(DB_PATH);

// Enable foreign keys
db.pragma('foreign_keys = ON');

// Initialize database schema
export function initializeDatabase() {
  // Create projects table
  db.exec(`
    CREATE TABLE IF NOT EXISTS projects (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      project_name TEXT NOT NULL,
      project_path TEXT,
      project_number TEXT,
      project_address TEXT,
      client_name TEXT,
      project_status TEXT,
      author TEXT,
      timestamp INTEGER NOT NULL,
      last_updated INTEGER NOT NULL,
      metadata TEXT
    )
  `);

  // Create rooms table
  db.exec(`
    CREATE TABLE IF NOT EXISTS rooms (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      project_id INTEGER NOT NULL,
      room_id TEXT NOT NULL,
      room_name TEXT,
      room_number TEXT,
      department TEXT,
      level TEXT,
      area REAL,
      perimeter REAL,
      occupancy TEXT,
      comments TEXT,
      timestamp INTEGER NOT NULL,
      metadata TEXT,
      FOREIGN KEY (project_id) REFERENCES projects(id) ON DELETE CASCADE,
      UNIQUE(project_id, room_id)
    )
  `);

  // Create index for faster queries
  db.exec(`
    CREATE INDEX IF NOT EXISTS idx_projects_name ON projects(project_name);
    CREATE INDEX IF NOT EXISTS idx_projects_timestamp ON projects(timestamp);
    CREATE INDEX IF NOT EXISTS idx_rooms_project_id ON rooms(project_id);
    CREATE INDEX IF NOT EXISTS idx_rooms_room_number ON rooms(room_number);
  `);

  // Model survey cache: one current digest per document plus snapshots that
  // allow "what changed since <time>" questions.
  db.exec(`
    CREATE TABLE IF NOT EXISTS model_digests (
      doc_key TEXT PRIMARY KEY,
      title TEXT,
      path TEXT,
      file_mtime INTEGER NOT NULL DEFAULT 0,
      captured_at INTEGER NOT NULL,
      digest TEXT NOT NULL
    );
    CREATE TABLE IF NOT EXISTS model_digest_history (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      doc_key TEXT NOT NULL,
      captured_at INTEGER NOT NULL,
      digest TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_digest_history ON model_digest_history(doc_key, captured_at);
  `);
}

// Initialize on module load
initializeDatabase();

export default db;
