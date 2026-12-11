import { RevitClientConnection } from "./SocketClient.js";
import { loadRevitConfig } from "./config.js";

// Mutex to serialize all Revit connections - prevents race conditions
// when multiple requests are made in parallel
let connectionMutex: Promise<void> = Promise.resolve();

/**
 * Connects to the Revit plugin, runs the operation and always closes the
 * connection. The plugin and the server share port and access token through
 * %APPDATA%\revit_mcp_plugin\config.json.
 */
export async function withRevitConnection<T>(
  operation: (client: RevitClientConnection) => Promise<T>
): Promise<T> {
  // Wait for any pending connection to complete before starting a new one
  const previousMutex = connectionMutex;
  let releaseMutex: () => void;
  connectionMutex = new Promise<void>((resolve) => {
    releaseMutex = resolve;
  });
  await previousMutex;

  try {
    const config = loadRevitConfig();
    const revitClient = new RevitClientConnection("127.0.0.1", config.port, config.token);

    try {
      await revitClient.connect();
      return await operation(revitClient);
    } finally {
      revitClient.disconnect();
    }
  } finally {
    // Release the mutex so the next request can proceed
    releaseMutex!();
  }
}
