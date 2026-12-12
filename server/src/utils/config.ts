import fs from "fs";
import os from "os";
import path from "path";

export interface RevitServerConfig {
  port: number;
  token: string;
  timeoutMs: number;
}

/**
 * The plugin writes this file on startup (and generates the access token).
 * Both processes run as the same Windows user, so the file acts as a
 * shared secret without putting it on the command line.
 */
export function getRevitConfigPath(): string {
  const appData = process.env.APPDATA || path.join(os.homedir(), ".config");
  return path.join(appData, "revit_mcp_plugin", "config.json");
}

export function loadRevitConfig(): RevitServerConfig {
  const configPath = getRevitConfigPath();

  let raw: string;
  try {
    raw = fs.readFileSync(configPath, "utf8");
  } catch {
    throw new Error(
      `Revit MCP config not found at ${configPath}. Start Revit, open a project and enable "Revit MCP Switch".`
    );
  }

  let parsed: Partial<RevitServerConfig>;
  try {
    parsed = JSON.parse(raw) as Partial<RevitServerConfig>;
  } catch {
    throw new Error(`Revit MCP config at ${configPath} is not valid JSON.`);
  }

  const port = Number(parsed.port);
  const token = typeof parsed.token === "string" ? parsed.token : "";
  const timeoutSeconds = Number((parsed as any).timeoutSeconds ?? 300);
  const timeoutMs =
    Math.min(Math.max(Number.isFinite(timeoutSeconds) ? timeoutSeconds : 300, 5), 3600) * 1000;

  if (!Number.isInteger(port) || port <= 0 || port > 65535) {
    throw new Error(`Revit MCP config has an invalid port: ${String(parsed.port)}.`);
  }

  if (!token) {
    throw new Error(`Revit MCP config at ${configPath} has no access token.`);
  }

  return { port, token, timeoutMs };
}
