import * as net from "net";

const AUTH_METHOD = "__auth";
const MAX_RESPONSE_BYTES = 32 * 1024 * 1024;

export class RevitClientConnection {
  host: string;
  port: number;
  token: string;
  timeoutMs: number;
  socket: net.Socket;
  isConnected: boolean = false;
  responseCallbacks: Map<string, (response: string) => void> = new Map();
  requestTimers: Map<string, ReturnType<typeof setTimeout>> = new Map();
  buffer: string = "";

  constructor(host: string, port: number, token: string, timeoutMs: number = 300000) {
    this.host = host;
    this.port = port;
    this.token = token;
    this.timeoutMs = timeoutMs;
    this.socket = new net.Socket();
    this.setupSocketListeners();
  }

  private setupSocketListeners(): void {
    this.socket.on("connect", () => {
      this.isConnected = true;
    });

    this.socket.on("data", (data) => {
      // Accumulate and extract complete top-level JSON values.
      this.buffer += data.toString();
      this.processBuffer();
    });

    this.socket.on("close", () => {
      this.isConnected = false;
    });

    this.socket.on("error", (error) => {
      console.error("RevitClientConnection error:", error);
      this.isConnected = false;
    });
  }

  /**
   * Extract complete top-level JSON objects from the buffer, tolerating
   * multiple messages concatenated in one TCP packet and partial messages
   * split across packets.
   */
  private processBuffer(): void {
    const out: string[] = [];
    let depth = 0;
    let inString = false;
    let escape = false;
    let start = -1;

    for (let i = 0; i < this.buffer.length; i++) {
      const ch = this.buffer[i];
      if (start === -1) {
        if (ch === "{" || ch === "[") {
          start = i;
          depth = 1;
          inString = false;
          escape = false;
        }
        continue;
      }
      if (inString) {
        if (escape) escape = false;
        else if (ch === "\\") escape = true;
        else if (ch === '"') inString = false;
        continue;
      }
      if (ch === '"') { inString = true; continue; }
      if (ch === "{" || ch === "[") depth++;
      else if (ch === "}" || ch === "]") {
        depth--;
        if (depth === 0) {
          out.push(this.buffer.slice(start, i + 1));
          start = -1;
        }
      }
    }
    this.buffer = start === -1 ? "" : this.buffer.slice(start);

    if (this.buffer.length > MAX_RESPONSE_BYTES) {
      console.error("Revit response exceeds the maximum size; closing connection.");
      this.socket.destroy();
      return;
    }

    for (const payload of out) this.handleResponse(payload);
  }

  public connect(timeoutMs: number = 5000): Promise<void> {
    if (this.isConnected) {
      return Promise.resolve();
    }

    return new Promise<void>((resolve, reject) => {
      let settled = false;

      const cleanup = () => {
        clearTimeout(timer);
        this.socket.removeListener("connect", onConnect);
        this.socket.removeListener("error", onError);
      };

      const fail = (error: Error) => {
        if (settled) return;
        settled = true;
        cleanup();
        this.socket.destroy();
        reject(error);
      };

      const onConnect = async () => {
        if (settled) return;
        try {
          await this.authenticate();
          settled = true;
          cleanup();
          resolve();
        } catch (error) {
          fail(error instanceof Error ? error : new Error(String(error)));
        }
      };

      const onError = (error: Error) => {
        fail(new Error(`connect to revit client failed: ${error.message}`));
      };

      const timer = setTimeout(() => {
        fail(new Error("connect to revit client failed: timeout"));
      }, timeoutMs);

      this.socket.once("connect", onConnect);
      this.socket.once("error", onError);
      this.socket.connect(this.port, this.host);
    });
  }

  private authenticate(): Promise<void> {
    return this.sendRequest(
      {
        jsonrpc: "2.0",
        method: AUTH_METHOD,
        params: { token: this.token },
      },
      5000
    ).then(() => undefined);
  }

  public disconnect(): void {
    this.isConnected = false;

    for (const timer of this.requestTimers.values()) {
      clearTimeout(timer);
    }
    this.requestTimers.clear();
    this.responseCallbacks.clear();

    try {
      this.socket.end();
    } catch {
      // ignore
    }
    this.socket.destroy();
  }

  private generateRequestId(): string {
    return Date.now().toString() + Math.random().toString().substring(2, 8);
  }

  private handleResponse(responseData: string): void {
    try {
      const response = JSON.parse(responseData);
      const requestId = response.id || "default";

      const callback = this.responseCallbacks.get(requestId);
      if (callback) {
        callback(responseData);
        this.responseCallbacks.delete(requestId);
      } else {
        console.error("No callback for response id:", requestId);
      }
    } catch (error) {
      console.error("Error parsing response:", error);
    }
  }

  private sendRequest(message: Record<string, unknown>, timeoutMs: number): Promise<any> {
    return new Promise((resolve, reject) => {
      const requestId = this.generateRequestId();
      const payload = { ...message, id: requestId };

      this.responseCallbacks.set(requestId, (responseData) => {
        const timer = this.requestTimers.get(requestId);
        if (timer) {
          clearTimeout(timer);
          this.requestTimers.delete(requestId);
        }

        try {
          const response = JSON.parse(responseData);
          if (response.error) {
            reject(new Error(response.error.message || "Unknown error from Revit"));
          } else {
            resolve(response.result);
          }
        } catch (error) {
          reject(new Error(`Failed to parse response: ${error instanceof Error ? error.message : String(error)}`));
        }
      });

      const timer = setTimeout(() => {
        if (this.responseCallbacks.has(requestId)) {
          this.responseCallbacks.delete(requestId);
          this.requestTimers.delete(requestId);
          reject(new Error(`Command timed out after ${Math.round(timeoutMs / 1000)}s: ${String(message.method)}`));
        }
      }, timeoutMs);

      this.requestTimers.set(requestId, timer);

      try {
        this.socket.write(JSON.stringify(payload) + "\n");
      } catch (error) {
        clearTimeout(timer);
        this.requestTimers.delete(requestId);
        this.responseCallbacks.delete(requestId);
        reject(error);
      }
    });
  }

  public sendCommand(command: string, params: any = {}, timeoutMs?: number): Promise<any> {
    if (!this.isConnected) {
      return Promise.reject(new Error("Not connected to Revit. Start Revit and enable Revit MCP Switch."));
    }

    return this.sendRequest(
      {
        jsonrpc: "2.0",
        method: command,
        params: params,
      },
      timeoutMs ?? this.timeoutMs
    );
  }
}
