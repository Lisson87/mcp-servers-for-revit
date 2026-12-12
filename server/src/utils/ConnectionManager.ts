import { RevitClientConnection } from "./SocketClient.js";
import { loadRevitConfig } from "./config.js";

// All Revit calls are serialized: one socket, one command at a time.
let connectionMutex: Promise<void> = Promise.resolve();
let sharedClient: RevitClientConnection | null = null;

/**
 * Reuses the plugin connection across tool calls. The plugin authenticates a
 * client once per socket, so reconnecting on every call wasted a handshake and
 * produced "protocol violation" noise when sockets raced.
 */
async function getClient(): Promise<RevitClientConnection> {
  if (sharedClient && sharedClient.isConnected) {
    return sharedClient;
  }

  const config = loadRevitConfig();
  const client = new RevitClientConnection("127.0.0.1", config.port, config.token, config.timeoutMs);
  await client.connect();
  sharedClient = client;
  return client;
}

export async function withRevitConnection<T>(
  operation: (client: RevitClientConnection) => Promise<T>
): Promise<T> {
  const previousMutex = connectionMutex;
  let releaseMutex: () => void;
  connectionMutex = new Promise<void>((resolve) => {
    releaseMutex = resolve;
  });
  await previousMutex;

  try {
    const client = await getClient();

    try {
      return await operation(client);
    } catch (error) {
      // Never reuse a socket after a failed command: drop it and reconnect on
      // the next call.
      client.disconnect();
      if (sharedClient === client) {
        sharedClient = null;
      }
      throw error;
    }
  } finally {
    releaseMutex!();
  }
}
