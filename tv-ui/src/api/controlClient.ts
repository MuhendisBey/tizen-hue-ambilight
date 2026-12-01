export type CaptureBackend = 'ppi_hw' | 'video_plane' | 'hybrid_auto';
export type EdgeMode = 'vertical_bars' | 'three_sided_gradient' | 'full_perimeter';

export interface EdgeDistribution {
  left: number;
  top: number;
  right: number;
  bottom: number;
}

export interface EdgeInsetPercent {
  horizontal: number;
  vertical: number;
}

export interface CustomPoint {
  x: number;
  y: number;
  weight: number;
}

export interface SyncConfig {
  enabled: boolean;
  capture_backend: CaptureBackend;
  edge_mode: EdgeMode;
  edge_distribution: EdgeDistribution;
  edge_inset_percent: EdgeInsetPercent;
  custom_points: CustomPoint[] | null;
  brightness: number;
  gamma: number;
  black_crush_threshold: number;
  smoothing_ms: number;
  auto_release_on_standby: boolean;
}

export interface RuntimeStatus {
  config: SyncConfig;
  telemetry: {
    tv_connected: boolean;
    tv_model: string;
    tv_power_state: string;
    active_capture_backend: string;
    actual_fps: number;
    total_sample_points: number;
    last_rc: number;
    last_error: string | null;
    hyperhdr_flatbuf_connected: boolean;
  };
  hyperhdr: {
    reachable: boolean;
    led_device_enabled: boolean | null;
    last_error: string | null;
  };
  home_assistant: {
    configured: boolean;
    connected: boolean;
    last_error: string | null;
  };
  effective_streaming: boolean;
  theoretical_ppi_fps: number;
  odd_points_parity_hint: boolean;
}

export const SERVICE_APP_ID = 'TizenAmbiS.CaptureService';
export const DEFAULT_CONTROL_URL = import.meta.env.VITE_CONTROL_URL || 'http://192.0.2.10:8765';

export function computeTheoreticalPpiFps(totalPoints: number, measureDelayMs = 20): number {
  if (totalPoints <= 0) return 0;
  const cycles = Math.ceil(totalPoints / 2);
  return Math.round((1000 / (measureDelayMs * cycles)) * 10) / 10;
}

export function hasOddParityBonus(totalPoints: number): boolean {
  return totalPoints > 0 && totalPoints % 2 === 1;
}

export function createDefaultStatus(): RuntimeStatus {
  return {
    config: {
      enabled: true,
      capture_backend: 'ppi_hw',
      edge_mode: 'vertical_bars',
      edge_distribution: { left: 4, top: 0, right: 4, bottom: 0 },
      edge_inset_percent: { horizontal: 10, vertical: 8 },
      custom_points: null,
      brightness: 85,
      gamma: 1.45,
      black_crush_threshold: 12,
      smoothing_ms: 260,
      auto_release_on_standby: true,
    },
    telemetry: {
      tv_connected: false,
      tv_model: 'Samsung 65QN90B',
      tv_power_state: 'on',
      active_capture_backend: 'ppi_hw',
      actual_fps: 12.5,
      total_sample_points: 8,
      last_rc: 0,
      last_error: null,
      hyperhdr_flatbuf_connected: false,
    },
    hyperhdr: {
      reachable: false,
      led_device_enabled: null,
      last_error: null,
    },
    home_assistant: {
      configured: false,
      connected: false,
      last_error: null,
    },
    effective_streaming: true,
    theoretical_ppi_fps: 12.5,
    odd_points_parity_hint: false,
  };
}

interface TizenWindow extends Window {
  tizen?: {
    application?: {
      getCurrentApplication(): { exit(): void };
      launchAppControl(
        control: unknown,
        appId: string,
        onSuccess?: () => void,
        onError?: (err: { message?: string }) => void
      ): void;
    };
    ApplicationControl?: new (
      operation: string,
      uri: string | null,
      mime: string | null,
      category: string | null,
      data: unknown[]
    ) => unknown;
    ApplicationControlData?: new (key: string, value: string[]) => unknown;
  };
}

export class ControlClient {
  private baseUrl: string;
  private ws: WebSocket | null = null;
  private mockState: RuntimeStatus = createDefaultStatus();
  private usingMock = false;
  private listeners: Array<(status: RuntimeStatus, serverOnline: boolean) => void> = [];

  constructor(baseUrl?: string) {
    let saved = '';
    try {
      saved = window.localStorage.getItem('tizen_hue_control_url') || '';
    } catch {
      saved = '';
    }
    this.baseUrl = (baseUrl || saved || DEFAULT_CONTROL_URL).replace(/\/+$/, '');
  }

  public getBaseUrl(): string {
    return this.baseUrl;
  }

  public isMockMode(): boolean {
    return this.usingMock;
  }

  public subscribe(cb: (status: RuntimeStatus, serverOnline: boolean) => void): () => void {
    this.listeners.push(cb);
    return () => {
      this.listeners = this.listeners.filter((fn) => fn !== cb);
    };
  }

  private emit(status: RuntimeStatus, online: boolean): void {
    this.listeners.forEach((cb) => cb(status, online));
  }

  public async fetchStatus(): Promise<RuntimeStatus> {
    try {
      const resp = await fetch(this.baseUrl + '/api/v1/status');
      if (!resp.ok) throw new Error('HTTP ' + resp.status);
      const status = (await resp.json()) as RuntimeStatus;
      this.usingMock = false;
      this.mockState = status;
      this.emit(status, true);
      return status;
    } catch {
      this.usingMock = true;
      this.emit(this.mockState, false);
      return this.mockState;
    }
  }

  public async patchConfig(patch: Partial<SyncConfig>): Promise<RuntimeStatus> {
    if (this.usingMock) {
      this.mockState = this.applyMockPatch(patch);
      this.emit(this.mockState, false);
      return this.mockState;
    }

    try {
      const resp = await fetch(this.baseUrl + '/api/v1/config', {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(patch),
      });
      if (!resp.ok) throw new Error('HTTP ' + resp.status);
      const status = (await resp.json()) as RuntimeStatus;
      this.usingMock = false;
      this.mockState = status;
      this.emit(status, true);
      return status;
    } catch {
      this.usingMock = true;
      this.mockState = this.applyMockPatch(patch);
      this.emit(this.mockState, false);
      return this.mockState;
    }
  }

  private applyMockPatch(patch: Partial<SyncConfig>): RuntimeStatus {
    const nextCfg: SyncConfig = {
      ...this.mockState.config,
      ...patch,
      edge_distribution: patch.edge_distribution
        ? { ...patch.edge_distribution }
        : { ...this.mockState.config.edge_distribution },
    };
    const total =
      nextCfg.edge_distribution.left +
      nextCfg.edge_distribution.top +
      nextCfg.edge_distribution.right +
      nextCfg.edge_distribution.bottom;
    return {
      ...this.mockState,
      config: nextCfg,
      effective_streaming: nextCfg.enabled,
      theoretical_ppi_fps: computeTheoreticalPpiFps(total),
      odd_points_parity_hint: hasOddParityBonus(total),
    };
  }

  public connectWebSocket(): void {
    const wsUrl = this.baseUrl.replace(/^http/, 'ws') + '/ws/ui';
    try {
      const ws = new WebSocket(wsUrl);
      this.ws = ws;
      ws.onmessage = (ev: MessageEvent) => {
        try {
          const msg = JSON.parse(String(ev.data)) as { type?: string; status?: RuntimeStatus };
          if (msg.type === 'status' && msg.status) {
            this.usingMock = false;
            this.mockState = msg.status;
            this.emit(msg.status, true);
          }
        } catch {
          // ignore malformed WS frames
        }
      };
      ws.onclose = () => {
        if (this.ws === ws) this.ws = null;
      };
    } catch {
      this.usingMock = true;
    }
  }

  public wakeCaptureService(): Promise<string> {
    const tzWin = window as TizenWindow;
    const tz = tzWin.tizen;
    if (!tz || !tz.application || !tz.ApplicationControl || !tz.ApplicationControlData) {
      return Promise.resolve('Browser preview mode: Tizen AppControl unavailable.');
    }

    return new Promise((resolve) => {
      try {
        const control = new tz.ApplicationControl!(
          'http://tizen.org/appcontrol/operation/default',
          null,
          null,
          null,
          [new tz.ApplicationControlData!('command', ['start'])]
        );
        tz.application!.launchAppControl(
          control,
          SERVICE_APP_ID,
          () => resolve('Capture service start signal dispatched.'),
          (err) => resolve('AppControl failed: ' + (err && err.message ? err.message : 'unknown error'))
        );
      } catch (e) {
        resolve('AppControl exception: ' + String(e));
      }
    });
  }

  public exitApp(): void {
    const tzWin = window as TizenWindow;
    if (tzWin.tizen && tzWin.tizen.application) {
      try {
        tzWin.tizen.application.getCurrentApplication().exit();
      } catch {
        // ignore in browser mode
      }
    }
  }
}
