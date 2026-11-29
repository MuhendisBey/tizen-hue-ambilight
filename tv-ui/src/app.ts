import './styles.css';
import {
  ControlClient,
  computeTheoreticalPpiFps,
  createDefaultStatus,
  hasOddParityBonus,
  type CaptureBackend,
  type EdgeDistribution,
  type EdgeMode,
  type RuntimeStatus,
} from './api/controlClient';
import { decodeRemoteKey, stepFocusGrid, type FocusGrid } from './input/dpadNavigator';

const FOCUS_GRID: FocusGrid = [
  [
    { id: 'btn-master-toggle', col: 0 },
    { id: 'btn-wake-service', col: 1 },
  ],
  [
    { id: 'btn-backend-ppi', col: 0 },
    { id: 'btn-backend-vplane', col: 1 },
    { id: 'btn-backend-hybrid', col: 2 },
  ],
  [
    { id: 'btn-mode-bars', col: 0 },
    { id: 'btn-mode-3sided', col: 1 },
    { id: 'btn-mode-perimeter', col: 2 },
  ],
  [
    { id: 'btn-preset-bars', col: 0 },
    { id: 'btn-preset-strip', col: 1 },
    { id: 'btn-preset-top', col: 2 },
  ],
  [
    { id: 'step-left', col: 0 },
    { id: 'step-top', col: 1 },
  ],
  [
    { id: 'step-right', col: 0 },
    { id: 'step-bottom', col: 1 },
  ],
  [{ id: 'slider-brightness', col: 0 }],
  [{ id: 'slider-gamma', col: 0 }],
  [{ id: 'slider-black-crush', col: 0 }],
  [{ id: 'slider-smoothing', col: 0 }],
];

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function clamp(val: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, val));
}

export class SettingsApp {
  private readonly root: HTMLElement;
  private readonly client: ControlClient;
  private status: RuntimeStatus = createDefaultStatus();
  private serverOnline = false;
  private focusedId = 'btn-master-toggle';
  private toastMessage = 'D-Pad: Navigate • Left/Right: Adjust Steppers & Sliders • Return: Exit';

  constructor(root: HTMLElement, client?: ControlClient) {
    this.root = root;
    this.client = client || new ControlClient();
  }

  public init(): void {
    this.client.subscribe((status, online) => {
      this.status = status;
      this.serverOnline = online;
      this.render();
    });

    window.addEventListener('keydown', (e: KeyboardEvent) => this.handleKeyDown(e));
    this.render();
    void this.client.fetchStatus().then(() => {
      void this.client.wakeCaptureService();
    });
    this.client.connectWebSocket();
  }

  private setFocus(id: string): void {
    this.focusedId = id;
    const all = this.root.querySelectorAll('.focusable');
    all.forEach((el) => {
      const match = el.getAttribute('data-focus-id') === id;
      el.classList.toggle('is-focused', match);
    });
  }

  private handleKeyDown(e: KeyboardEvent): void {
    const key = decodeRemoteKey(e.keyCode);
    if (!key) return;
    e.preventDefault();

    if (key === 'back') {
      this.client.exitApp();
      return;
    }

    if (key === 'ok') {
      this.activateControl(this.focusedId);
      return;
    }

    if ((key === 'left' || key === 'right') && this.isAdjustableControl(this.focusedId)) {
      this.adjustControl(this.focusedId, key === 'right' ? 1 : -1);
      return;
    }

    const nextId = stepFocusGrid(FOCUS_GRID, this.focusedId, key);
    this.setFocus(nextId);
  }

  private isAdjustableControl(id: string): boolean {
    return (
      id.indexOf('step-') === 0 ||
      id.indexOf('slider-') === 0
    );
  }

  private activateControl(id: string): void {
    const cfg = this.status.config;
    if (id === 'btn-master-toggle') {
      void this.client.patchConfig({ enabled: !cfg.enabled });
    } else if (id === 'btn-wake-service') {
      void this.client.wakeCaptureService().then((msg) => {
        this.toastMessage = msg;
        this.render();
      });
    } else if (id === 'btn-backend-ppi') {
      this.setBackend('ppi_hw');
    } else if (id === 'btn-backend-vplane') {
      this.setBackend('video_plane');
    } else if (id === 'btn-backend-hybrid') {
      this.setBackend('hybrid_auto');
    } else if (id === 'btn-mode-bars') {
      this.setEdgeMode('vertical_bars');
    } else if (id === 'btn-mode-3sided') {
      this.setEdgeMode('three_sided_gradient');
    } else if (id === 'btn-mode-perimeter') {
      this.setEdgeMode('full_perimeter');
    } else if (id === 'btn-preset-bars') {
      void this.client.patchConfig({
        edge_mode: 'vertical_bars',
        edge_distribution: { left: 3, top: 0, right: 3, bottom: 0 },
      });
    } else if (id === 'btn-preset-strip') {
      void this.client.patchConfig({
        edge_mode: 'three_sided_gradient',
        edge_distribution: { left: 3, top: 1, right: 3, bottom: 0 },
      });
    } else if (id === 'btn-preset-top') {
      void this.client.patchConfig({
        edge_mode: 'three_sided_gradient',
        edge_distribution: { left: 2, top: 6, right: 2, bottom: 0 },
      });
    }
  }

  private setBackend(capture_backend: CaptureBackend): void {
    void this.client.patchConfig({ capture_backend });
  }

  private setEdgeMode(edge_mode: EdgeMode): void {
    void this.client.patchConfig({ edge_mode });
  }

  private adjustControl(id: string, deltaSign: number): void {
    const cfg = this.status.config;
    const dist: EdgeDistribution = { ...cfg.edge_distribution };

    if (id === 'step-left') {
      dist.left = clamp(dist.left + deltaSign, 0, 12);
      void this.client.patchConfig({ edge_distribution: dist });
    } else if (id === 'step-top') {
      dist.top = clamp(dist.top + deltaSign, 0, 12);
      void this.client.patchConfig({ edge_distribution: dist });
    } else if (id === 'step-right') {
      dist.right = clamp(dist.right + deltaSign, 0, 12);
      void this.client.patchConfig({ edge_distribution: dist });
    } else if (id === 'step-bottom') {
      dist.bottom = clamp(dist.bottom + deltaSign, 0, 12);
      void this.client.patchConfig({ edge_distribution: dist });
    } else if (id === 'slider-brightness') {
      void this.client.patchConfig({ brightness: clamp(cfg.brightness + deltaSign * 5, 10, 100) });
    } else if (id === 'slider-gamma') {
      const next = Math.round(clamp(cfg.gamma + deltaSign * 0.1, 1.0, 2.8) * 10) / 10;
      void this.client.patchConfig({ gamma: next });
    } else if (id === 'slider-black-crush') {
      void this.client.patchConfig({
        black_crush_threshold: clamp(cfg.black_crush_threshold + deltaSign * 2, 0, 80),
      });
    } else if (id === 'slider-smoothing') {
      void this.client.patchConfig({
        smoothing_ms: clamp(cfg.smoothing_ms + deltaSign * 10, 50, 400),
      });
    }
  }

  private pill(label: string, variant: 'ok' | 'warn' | 'err'): string {
    return (
      '<span class="pill pill--' +
      variant +
      '"><span class="pill-dot"></span>' +
      escapeHtml(label) +
      '</span>'
    );
  }

  private focusCls(id: string, extra = ''): string {
    return 'focusable' + (extra ? ' ' + extra : '') + (this.focusedId === id ? ' is-focused' : '');
  }

  public render(): void {
    const cfg = this.status.config;
    const tel = this.status.telemetry;
    const dist = cfg.edge_distribution;
    const totalPoints = dist.left + dist.top + dist.right + dist.bottom;
    const theoFps = computeTheoreticalPpiFps(totalPoints);
    const oddHint = hasOddParityBonus(totalPoints);

    const serverPill = this.serverOnline
      ? this.pill('Control Server: Connected', 'ok')
      : this.pill('Control Server: Mock Preview', 'warn');

    const servicePill = tel.tv_connected
      ? this.pill(
          'Capture: ' + tel.active_capture_backend + ' @ ' + tel.actual_fps.toFixed(1) + ' FPS',
          'ok'
        )
      : this.pill('Capture Service: Offline', 'err');

    const hyperPill = this.status.hyperhdr.reachable
      ? this.pill(
          'HyperHDR: ' + (this.status.hyperhdr.led_device_enabled ? 'Streaming' : 'Standby'),
          'ok'
        )
      : this.pill('HyperHDR: Waiting', 'warn');

    const powerPill = this.pill(
      'TV Power: ' + tel.tv_power_state.toUpperCase(),
      tel.tv_power_state === 'standby' ? 'warn' : 'ok'
    );

    const brightnessPct = ((cfg.brightness - 10) / 90) * 100;
    const gammaPct = ((cfg.gamma - 1.0) / 1.8) * 100;
    const crushPct = (cfg.black_crush_threshold / 80) * 100;
    const smoothPct = ((cfg.smoothing_ms - 50) / 350) * 100;

    this.root.innerHTML =
      '<div class="shell">' +
      '<header class="header">' +
      '<div>' +
      '<div class="brand-title">Tizen Hue Sync</div>' +
      '<div class="brand-subtitle">' +
      escapeHtml(tel.tv_model || 'Samsung 65QN90B') +
      ' • Tizen 6.5 (Chromium 85) • ' +
      escapeHtml(this.client.getBaseUrl()) +
      '</div>' +
      '</div>' +
      '<div class="pills">' +
      serverPill +
      servicePill +
      hyperPill +
      powerPill +
      '</div>' +
      '</header>' +
      '<main class="grid">' +
      '<section class="panel">' +
      '<div class="panel-title">Capture & Edge Topology</div>' +
      '<div class="row">' +
      '<button data-focus-id="btn-master-toggle" class="' +
      this.focusCls('btn-master-toggle', 'btn ' + (cfg.enabled ? 'btn-active' : 'btn-off')) +
      '">Master Ambilight: ' +
      (cfg.enabled ? 'ON' : 'OFF') +
      '</button>' +
      '<button data-focus-id="btn-wake-service" class="' +
      this.focusCls('btn-wake-service', 'btn btn-primary') +
      '">Start / Restart Capture Service</button>' +
      '</div>' +
      '<div class="preset-group">' +
      this.choiceBtn('btn-backend-ppi', 'HW PPI [Stable/DRM-Safe]', cfg.capture_backend === 'ppi_hw') +
      this.choiceBtn('btn-backend-vplane', 'Video Plane [960x540 HDR]', cfg.capture_backend === 'video_plane') +
      this.choiceBtn('btn-backend-hybrid', 'Hybrid Auto [Fallback]', cfg.capture_backend === 'hybrid_auto') +
      '</div>' +
      '<div class="preset-group">' +
      this.choiceBtn('btn-mode-bars', 'Vertical Bars (2x Play)', cfg.edge_mode === 'vertical_bars') +
      this.choiceBtn('btn-mode-3sided', '3-Sided Gradient (Strip)', cfg.edge_mode === 'three_sided_gradient') +
      this.choiceBtn('btn-mode-perimeter', 'Full Perimeter (4-Sided)', cfg.edge_mode === 'full_perimeter') +
      '</div>' +
      '<div class="preset-group">' +
      '<button data-focus-id="btn-preset-bars" class="' +
      this.focusCls('btn-preset-bars', 'btn') +
      '">2x Vertical Bars [3-0-3-0]</button>' +
      '<button data-focus-id="btn-preset-strip" class="' +
      this.focusCls('btn-preset-strip', 'btn') +
      '">3-Sided Strip [3-1-3-0]</button>' +
      '<button data-focus-id="btn-preset-top" class="' +
      this.focusCls('btn-preset-top', 'btn') +
      '">Top-Heavy Tubes [2-6-2-0]</button>' +
      '</div>' +
      '<div class="stepper-grid">' +
      this.stepperHtml('step-left', 'Left Edge', dist.left) +
      this.stepperHtml('step-top', 'Top Edge', dist.top) +
      this.stepperHtml('step-right', 'Right Edge', dist.right) +
      this.stepperHtml('step-bottom', 'Bottom Edge', dist.bottom) +
      '</div>' +
      '<div class="metrics-bar">' +
      '<span>Total Sample Points: <strong>' +
      totalPoints +
      '</strong></span>' +
      '<span>Theoretical PPI FPS: <strong>' +
      theoFps.toFixed(1) +
      ' Hz</strong></span>' +
      '</div>' +
      (oddHint
        ? '<div class="parity-hint">2-Slot Hardware Parity: ' +
          totalPoints +
          ' points uses ' +
          Math.ceil(totalPoints / 2) +
          ' cycles — adding +1 point (' +
          (totalPoints + 1) +
          ' total) increases detail at the exact same ' +
          theoFps.toFixed(1) +
          ' FPS!</div>'
        : '') +
      '</section>' +
      '<section class="panel">' +
      '<div class="panel-title">10-Bit Tone & Smoothing Tuning</div>' +
      this.sliderHtml('slider-brightness', 'Brightness', cfg.brightness + '%', brightnessPct) +
      this.sliderHtml('slider-gamma', 'Gamma Curve', cfg.gamma.toFixed(1), gammaPct) +
      this.sliderHtml('slider-black-crush', 'Dark Scene Black-Crush', String(cfg.black_crush_threshold), crushPct) +
      this.sliderHtml('slider-smoothing', 'HyperHDR Smoothing', cfg.smoothing_ms + ' ms', smoothPct) +
      '<div class="metrics-bar">' +
      '<span>Edge Inset: <strong>H ' +
      cfg.edge_inset_percent.horizontal +
      '% / V ' +
      cfg.edge_inset_percent.vertical +
      '%</strong></span>' +
      '<span>Standby Auto-Release: <strong>' +
      (cfg.auto_release_on_standby ? 'ON' : 'OFF') +
      '</strong></span>' +
      '</div>' +
      '</section>' +
      '</main>' +
      '<footer class="footer">' +
      '<span>' +
      escapeHtml(this.toastMessage) +
      '</span>' +
      '<span>v0.1.0 • Package TizenAmbiU</span>' +
      '</footer>' +
      '</div>';

    this.bindClicks();
  }

  private choiceBtn(id: string, label: string, active: boolean): string {
    return (
      '<button data-focus-id="' +
      id +
      '" class="' +
      this.focusCls(id, 'btn' + (active ? ' btn-primary' : '')) +
      '">' +
      escapeHtml(label) +
      '</button>'
    );
  }

  private stepperHtml(id: string, label: string, value: number): string {
    return (
      '<div data-focus-id="' +
      id +
      '" class="' +
      this.focusCls(id, 'stepper') +
      '">' +
      '<span>' +
      escapeHtml(label) +
      '</span>' +
      '<span class="stepper-val">◄ ' +
      value +
      ' ►</span>' +
      '</div>'
    );
  }

  private sliderHtml(id: string, label: string, valueLabel: string, pct: number): string {
    return (
      '<div data-focus-id="' +
      id +
      '" class="' +
      this.focusCls(id, 'slider-control') +
      '">' +
      '<span style="min-width: 230px">' +
      escapeHtml(label) +
      '</span>' +
      '<div class="slider-track"><div class="slider-fill" style="width:' +
      pct.toFixed(1) +
      '%"></div></div>' +
      '<span style="min-width: 80px; text-align:right; font-weight:700">' +
      escapeHtml(valueLabel) +
      '</span>' +
      '</div>'
    );
  }

  private bindClicks(): void {
    const nodes = this.root.querySelectorAll('.focusable');
    nodes.forEach((el) => {
      el.addEventListener('click', () => {
        const id = el.getAttribute('data-focus-id');
        if (!id) return;
        this.setFocus(id);
        if (this.isAdjustableControl(id)) {
          this.adjustControl(id, 1);
        } else {
          this.activateControl(id);
        }
      });
    });
  }
}

if (typeof document !== 'undefined') {
  const container = document.getElementById('app');
  if (container) {
    new SettingsApp(container).init();
  }
}
