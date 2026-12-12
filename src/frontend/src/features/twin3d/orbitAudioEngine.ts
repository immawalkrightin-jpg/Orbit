/**
 * ORBIT adaptive music + retro RPG SFX, built on the browser-native Web Audio API.
 * Signal chain: musicBus + sfxBus -> lowpass 2400 Hz -> compressor -> master gain -> speakers.
 */
import type { TwinAudioMode } from './twinTypes';

/** A destination for voices: the dry path plus the echo send used by melody voices. */
interface Bus {
  dry: GainNode;
  echo: GainNode;
}

interface ThemeState {
  bus: Bus;
  fade: { from: number; to: number; start: number; end: number };
  step: number;
  nextTime: number;
}

/** [16th-note step inside the bar, MIDI note, length in steps] */
type Phrase = ReadonlyArray<readonly [number, number, number]>;

const MODES: readonly TwinAudioMode[] = ['shallows', 'simulation', 'ai-chat'];
const BPM: Record<TwinAudioMode, number> = { shallows: 86, simulation: 126, 'ai-chat': 78 };

const SCHEDULER_MS = 40;
const LOOKAHEAD_S = 0.13;
const CROSSFADE_S = 1.8;

const hz = (midi: number) => 440 * 2 ** ((midi - 69) / 12);

// The ORBIT leitmotif: 4 bars, D4..A5.
const LEITMOTIF: readonly Phrase[] = [
  [[0, 69, 4], [4, 74, 2], [6, 76, 2], [8, 77, 4], [12, 76, 2], [14, 69, 2]],
  [[0, 74, 6], [6, 69, 2], [8, 65, 4], [12, 69, 4]],
  [[0, 72, 4], [4, 76, 2], [6, 77, 2], [8, 81, 4], [12, 79, 2], [14, 76, 2]],
  [[0, 76, 4], [4, 74, 2], [6, 73, 6], [12, 64, 4]],
];

// Dm9 -> Bbmaj7 -> Fmaj7 -> A7
const CHORDS: ReadonlyArray<readonly number[]> = [
  [65, 69, 72, 76],
  [62, 65, 69, 70],
  [64, 65, 69, 72],
  [64, 67, 69, 73],
];
const ROOTS = [38, 46, 41, 45];
const WALK: ReadonlyArray<readonly number[]> = [
  [38, 41, 43, 45],
  [46, 45, 41, 43],
  [41, 45, 48, 46],
  [45, 49, 52, 40],
];
const REPLIES: readonly Phrase[] = [
  [],
  [[10, 74, 2], [12, 77, 2], [14, 76, 4]],
  [],
  [[8, 76, 2], [10, 73, 2], [14, 74, 4]],
];

// One HEAD request per URL for the lifetime of the page. The Vite dev server answers unknown paths with the
// SPA index.html (200 + text/html), so only a genuine audio/* content type counts as an existing track.
const trackProbes = new Map<string, Promise<boolean>>();

function probeTrack(url: string): Promise<boolean> {
  let probe = trackProbes.get(url);
  if (!probe) {
    probe = fetch(url, { method: 'HEAD' })
      .then((res) => res.ok && (res.headers.get('content-type') ?? '').toLowerCase().startsWith('audio/'))
      .catch(() => false);
    trackProbes.set(url, probe);
  }
  return probe;
}

export class OrbitAudioEngine {
  private ctx: AudioContext | null = null;
  private master: GainNode | null = null;
  private sfx: Bus | null = null;
  private themes: Record<TwinAudioMode, ThemeState> | null = null;
  private noise: AudioBuffer | null = null;
  private timer: number | undefined;
  private haltTimer: number | undefined;
  private enabled = false;
  private disposed = false;
  private volume = 0.72;
  private theme: TwinAudioMode = 'shallows';
  /** undefined = still probing, null = procedural, element = drop-in mp3. */
  private tracks: Partial<Record<TwinAudioMode, HTMLAudioElement | null>> = {};
  private tracksRequested = false;
  private lastPlayed = new Map<string, number>();

  // ---- Public API --------------------------------------------------------------------------

  async setEnabled(enabled: boolean): Promise<boolean> {
    if (this.disposed) return false;
    this.enabled = enabled;
    window.clearTimeout(this.haltTimer);

    if (!enabled) {
      this.rampMaster(0, 0.07);
      this.haltTimer = window.setTimeout(() => this.halt(), 350);
      return false;
    }

    try {
      // Created synchronously so it still counts as part of the click gesture.
      const ctx = this.ctx ?? this.buildGraph();
      await ctx.resume();
    } catch {
      this.enabled = false;
      return false;
    }
    // A later click or dispose() may have superseded this call.
    if (this.disposed || !this.enabled || !this.ctx) return this.enabled;

    this.loadTracks();
    if (this.timer === undefined) {
      MODES.forEach((mode) => {
        this.fadeTo(mode, mode === this.theme ? 1 : 0, 0);
        this.restart(mode);
      });
      this.timer = window.setInterval(() => this.tick(), SCHEDULER_MS);
    }
    this.rampMaster(this.volume, 0.25);
    return true;
  }

  isEnabled(): boolean {
    return this.enabled;
  }

  setVolume(volume: number): void {
    this.volume = Math.min(1, Math.max(0, volume));
    if (this.enabled) this.rampMaster(this.volume, 0.05);
  }

  setTheme(mode: TwinAudioMode): void {
    if (mode === this.theme) return;
    this.theme = mode;
    const { ctx, themes } = this;
    if (!ctx || !themes) return;
    const running = this.timer !== undefined;
    // Start from the top unless this theme is still fading out.
    if (ctx.currentTime >= themes[mode].fade.end) this.restart(mode);
    MODES.forEach((item) => {
      if (item === mode || this.level(item) > 0) {
        this.fadeTo(item, item === mode ? 1 : 0, running ? CROSSFADE_S : 0);
      }
    });
  }

  dispose(): void {
    this.disposed = true;
    this.enabled = false;
    window.clearTimeout(this.haltTimer);
    window.clearInterval(this.timer);
    this.timer = undefined;
    MODES.forEach((mode) => {
      const el = this.tracks[mode];
      if (!el) return;
      el.pause();
      el.removeAttribute('src');
      el.load();
    });
    this.tracks = {};
    void this.ctx?.close().catch(() => undefined);
    this.ctx = null;
    this.master = null;
    this.sfx = null;
    this.themes = null;
  }

  // ---- SFX ---------------------------------------------------------------------------------

  playServerHover(index: number): void {
    const out = this.sfxReady('server-hover', 85);
    if (!out) return;
    const scale = [62, 65, 67, 69, 72];
    const base = scale[Math.abs(index) % scale.length];
    // Shimmer is the fifth (pitch class), folded down when it would leave the warm D4-C5 register.
    const fifth = base + 7 <= 72 ? base + 7 : base - 5;
    this.pluck(hz(base), out.at, 0.13, 0.36, out.bus);
    this.playMusicBox(hz(fifth), out.at + 0.028, 0.13, 0.14, out.bus);
  }

  playServerSelect(): void {
    const out = this.sfxReady('server-select', 60);
    if (!out) return;
    this.playWarmPulse(hz(69), out.at, 0.12, 0.24, out.bus);
    this.playWarmPulse(hz(74), out.at + 0.07, 0.28, 0.24, out.bus);
  }

  playCableHover(connectedCount: number): void {
    const out = this.sfxReady('cable-hover', 110);
    if (!out) return;
    const count = Math.min(5, Math.max(2, connectedCount));
    [62, 65, 69, 72, 76].slice(0, count).forEach((note, i) => {
      this.playMusicBox(hz(note), out.at + i * 0.032, 0.35, 0.26, out.bus);
    });
  }

  playCableSelect(): void {
    const out = this.sfxReady('cable-select', 60);
    if (!out) return;
    this.playRhodesChord([hz(65), hz(72)], out.at, 0.55, 0.51, out.bus);
  }

  playArenaResize(direction: 'expand' | 'shrink'): void {
    const out = this.sfxReady('arena', 180);
    if (!out) return;
    const notes = direction === 'expand' ? [62, 69, 74] : [69, 65, 62];
    notes.forEach((note, i) => this.playMusicBox(hz(note), out.at + i * 0.075, 0.4, 0.31, out.bus));
  }

  playFlowToggle(active: boolean): void {
    const out = this.sfxReady('flow', 120);
    if (!out) return;
    const notes = active ? [65, 69, 74] : [69, 65];
    notes.forEach((note, i) => this.playWarmPulse(hz(note), out.at + i * 0.085, 0.2, 0.22, out.bus));
  }

  playFaultAlert(): void {
    const out = this.sfxReady('fault', 2000);
    if (!out) return;
    this.playTriBass(hz(55), out.at, 0.14, 0.68, out.bus);
    this.playTriBass(hz(51), out.at + 0.17, 0.24, 0.68, out.bus);
  }

  private sfxReady(key: string, cooldownMs: number): { bus: Bus; at: number } | null {
    if (!this.enabled || !this.sfx || this.ctx?.state !== 'running') return null;
    const now = performance.now();
    if (now - (this.lastPlayed.get(key) ?? -Infinity) < cooldownMs) return null;
    this.lastPlayed.set(key, now);
    return { bus: this.sfx, at: this.ctx.currentTime + 0.005 };
  }

  // ---- Graph, fades, transport -------------------------------------------------------------

  private buildGraph(): AudioContext {
    const ctx = new AudioContext();
    this.ctx = ctx;

    const gain = (value: number, dest: AudioNode) => {
      const node = ctx.createGain();
      node.gain.value = value;
      node.connect(dest);
      return node;
    };
    const lowpass = (frequency: number) => {
      const node = ctx.createBiquadFilter();
      node.type = 'lowpass';
      node.frequency.value = frequency;
      node.Q.value = 0.7;
      return node;
    };

    const master = gain(0, ctx.destination);
    const compressor = ctx.createDynamicsCompressor();
    compressor.threshold.value = -8;
    compressor.knee.value = 24;
    compressor.ratio.value = 2.5;
    compressor.attack.value = 0.01;
    compressor.release.value = 0.25;
    compressor.connect(master);
    const warm = lowpass(2400);
    warm.connect(compressor);
    const musicBus = gain(1, warm);
    const sfxBus = gain(1, warm);

    // Echo: 0.28 s delay -> 1400 Hz lowpass -> feedback + wet return.
    const delay = ctx.createDelay(1);
    delay.delayTime.value = 0.28;
    const damp = lowpass(1400);
    delay.connect(damp);
    damp.connect(gain(0.22, delay));
    damp.connect(gain(0.18, musicBus));

    const theme = (mode: TwinAudioMode): ThemeState => {
      const level = mode === this.theme ? 1 : 0;
      return {
        bus: { dry: gain(level, musicBus), echo: gain(level, delay) },
        fade: { from: level, to: level, start: 0, end: 0 },
        step: 0,
        nextTime: 0,
      };
    };
    this.themes = { shallows: theme('shallows'), simulation: theme('simulation'), 'ai-chat': theme('ai-chat') };
    this.sfx = { dry: sfxBus, echo: gain(0.6, delay) };
    this.master = master;

    this.noise = ctx.createBuffer(1, Math.ceil(ctx.sampleRate * 0.05), ctx.sampleRate);
    const samples = this.noise.getChannelData(0);
    for (let i = 0; i < samples.length; i += 1) samples[i] = Math.random() * 2 - 1;

    return ctx;
  }

  private rampMaster(target: number, timeConstant: number): void {
    if (!this.ctx || !this.master) return;
    const param = this.master.gain;
    param.cancelScheduledValues(this.ctx.currentTime);
    param.setTargetAtTime(target, this.ctx.currentTime, timeConstant);
  }

  /** Current crossfade gain of a theme, computed from its fade so it can be interrupted cleanly. */
  private level(mode: TwinAudioMode): number {
    if (!this.ctx || !this.themes) return 0;
    const { from, to, start, end } = this.themes[mode].fade;
    const now = this.ctx.currentTime;
    if (now >= end) return to;
    const progress = Math.max(0, (now - start) / (end - start));
    return Math.sin(Math.asin(from) + (Math.asin(to) - Math.asin(from)) * progress);
  }

  /** Equal-power fade: linear in angle, sine in gain. */
  private fadeTo(mode: TwinAudioMode, to: number, seconds: number): void {
    if (!this.ctx || !this.themes) return;
    const state = this.themes[mode];
    const from = Math.min(1, Math.max(0, this.level(mode)));
    const now = this.ctx.currentTime;
    const a = Math.asin(from);
    const b = Math.asin(to);
    [state.bus.dry.gain, state.bus.echo.gain].forEach((param) => {
      param.cancelScheduledValues(now);
      param.setValueAtTime(seconds > 0 ? from : to, now);
      if (seconds <= 0) return;
      for (let i = 1; i <= 12; i += 1) {
        param.linearRampToValueAtTime(Math.sin(a + ((b - a) * i) / 12), now + (seconds * i) / 12);
      }
    });
    state.fade = { from, to, start: now, end: now + seconds };
  }

  private restart(mode: TwinAudioMode): void {
    if (!this.ctx || !this.themes) return;
    this.themes[mode].step = 0;
    this.themes[mode].nextTime = this.ctx.currentTime + 0.06;
  }

  private halt(): void {
    window.clearInterval(this.timer);
    this.timer = undefined;
    MODES.forEach((mode) => this.tracks[mode]?.pause());
    void this.ctx?.suspend().catch(() => undefined);
  }

  private loadTracks(): void {
    if (this.tracksRequested) return;
    this.tracksRequested = true;
    MODES.forEach((mode) => {
      const url = `/audio/${mode}.mp3`;
      void probeTrack(url).then((exists) => {
        if (this.disposed || !this.ctx || !this.themes) return;
        if (!exists) {
          this.tracks[mode] = null;
          return;
        }
        const el = new Audio(url);
        el.loop = true;
        el.preload = 'auto';
        el.addEventListener('error', () => {
          if (!this.disposed) this.tracks[mode] = null;
        });
        this.ctx.createMediaElementSource(el).connect(this.themes[mode].bus.dry);
        this.tracks[mode] = el;
      });
    });
  }

  private tick(): void {
    const { ctx, themes } = this;
    if (!ctx || !themes || ctx.state !== 'running') return;
    const now = ctx.currentTime;

    MODES.forEach((mode) => {
      const state = themes[mode];
      const live = mode === this.theme || now < state.fade.end;
      const track = this.tracks[mode];

      if (track) {
        if (live && track.paused) {
          track.play().catch((error: unknown) => {
            // AbortError only means pause() won the race; anything else falls back to synth.
            if (error instanceof Error && error.name === 'AbortError') return;
            if (!this.disposed) this.tracks[mode] = null;
          });
        } else if (!live && !track.paused) {
          track.pause();
        }
        return;
      }
      if (!live || track === undefined) {
        state.nextTime = Math.max(state.nextTime, now + 0.05);
        return;
      }

      const stepSeconds = 60 / BPM[mode] / 4;
      // Skip, rather than burst, any notes missed while the timer was throttled.
      if (state.nextTime < now) state.nextTime = now + 0.02;
      while (state.nextTime < now + LOOKAHEAD_S) {
        this.scheduleStep(mode, state.step, state.nextTime, stepSeconds, state.bus);
        state.step = (state.step + 1) % 64;
        state.nextTime += stepSeconds;
      }
    });
  }

  // ---- Themes ------------------------------------------------------------------------------

  private scheduleStep(mode: TwinAudioMode, step: number, time: number, s: number, bus: Bus): void {
    const bar = Math.floor(step / 16);
    const beat = step % 16;
    const chord = CHORDS[bar];
    const root = ROOTS[bar];

    if (mode === 'shallows') {
      LEITMOTIF[bar].forEach(([at, note, length]) => {
        if (at === beat) this.playMusicBox(hz(note), time, s * length + 0.5, 0.36, bus);
      });
      if (beat % 4 === 2) this.playMusicBox(hz(chord[(beat - 2) / 4]), time, s * 4, 0.11, bus);
      if (beat === 0) this.playRhodesChord(chord.map(hz), time, s * 16, 0.28, bus);
      if (beat === 0 || beat === 10) this.playTriBass(hz(root), time, s * (beat === 0 ? 8 : 5), 0.30, bus);
    } else if (mode === 'simulation') {
      LEITMOTIF[bar].forEach(([at, note, length]) => {
        if (at === beat) this.playWarmPulse(hz(note), time, s * length * 0.95, 0.22, bus);
      });
      if (beat % 2 === 0) {
        // Octave bounce, using the fifth where an octave would climb above A3.
        const upper = root + 12 <= 57 ? root + 12 : root + 7;
        this.playTriBass(hz(beat % 4 === 0 ? root : upper), time, s * 1.7, 0.34, bus);
      }
      if (beat % 8 === 0) this.playSoftDrum('kick', time, 0.42, bus);
      if (beat % 4 === 2) this.playSoftDrum('hat', time, 0.08, bus);
    } else {
      const t = beat % 4 === 2 ? time + s * 0.66 : time; // swung off-beats
      if (beat === 0) this.playRhodesChord(chord.map(hz), t, s * 9, 0.38, bus);
      if (beat === 10) this.playRhodesChord(chord.map(hz), t, s * 5, 0.24, bus);
      if (beat % 4 === 0) this.playTriBass(hz(WALK[bar][beat / 4]), t, s * 3.4, 0.30, bus);
      REPLIES[bar].forEach(([at, note, length]) => {
        if (at === beat) this.playMusicBox(hz(note), t, s * length + 0.3, 0.22, bus);
      });
    }
  }

  // ---- Voices ------------------------------------------------------------------------------

  /** Click-free envelope: linear attack, exponential decay to silence. */
  private envelope(start: number, attack: number, duration: number, vol: number, dests: AudioNode[]): GainNode {
    const env = this.ctx!.createGain();
    env.gain.setValueAtTime(0, start);
    env.gain.linearRampToValueAtTime(vol, start + attack);
    env.gain.exponentialRampToValueAtTime(0.0001, start + Math.max(duration, attack + 0.01));
    dests.forEach((dest) => env.connect(dest));
    return env;
  }

  private osc(
    type: OscillatorType, freq: number, start: number, duration: number, dest: AudioNode, cleanup?: AudioNode,
  ): OscillatorNode {
    const node = this.ctx!.createOscillator();
    node.type = type;
    node.frequency.setValueAtTime(freq, start);
    node.connect(dest);
    node.start(start);
    node.stop(start + duration + 0.03);
    node.onended = () => {
      node.disconnect();
      cleanup?.disconnect();
    };
    return node;
  }

  private filter(type: BiquadFilterType, freq: number, dest: AudioNode): BiquadFilterNode {
    const node = this.ctx!.createBiquadFilter();
    node.type = type;
    node.frequency.value = freq;
    node.Q.value = 0.7;
    node.connect(dest);
    return node;
  }

  private playMusicBox(freq: number, startTime: number, duration: number, vol: number, bus: Bus): void {
    const env = this.envelope(startTime, 0.012, duration, vol, [bus.dry, bus.echo]);
    const harmonic = this.ctx!.createGain();
    harmonic.gain.value = 0.16;
    harmonic.connect(env);
    this.osc('triangle', freq, startTime, duration, env, env);
    this.osc('sine', freq * 2, startTime, duration, harmonic, harmonic);
  }

  private playWarmPulse(freq: number, startTime: number, duration: number, vol: number, bus: Bus): void {
    const env = this.envelope(startTime, 0.008, duration, vol, [bus.dry, bus.echo]);
    const tone = this.filter('lowpass', 1500, env);
    tone.frequency.setValueAtTime(1500, startTime);
    tone.frequency.exponentialRampToValueAtTime(850, startTime + duration);
    this.osc('square', freq, startTime, duration, tone, env);
  }

  private playTriBass(freq: number, startTime: number, duration: number, vol: number, bus: Bus): void {
    const env = this.envelope(startTime, 0.01, duration, vol, [bus.dry]);
    // Hold the note, then release over the last stretch.
    env.gain.cancelScheduledValues(startTime + 0.01);
    env.gain.linearRampToValueAtTime(vol, startTime + 0.01);
    env.gain.setValueAtTime(vol, startTime + duration * 0.7);
    env.gain.exponentialRampToValueAtTime(0.0001, startTime + duration);
    this.osc('triangle', freq, startTime, duration, env, env);
  }

  private playRhodesChord(freqs: number[], startTime: number, duration: number, vol: number, bus: Bus): void {
    const env = this.envelope(startTime, 0.025, duration, vol / freqs.length, [bus.dry]);
    const tone = this.filter('lowpass', 1600, env);
    freqs.forEach((freq) => {
      this.osc('sine', freq, startTime, duration, tone, env);
      this.osc('triangle', freq, startTime, duration, tone).detune.value = 2;
    });
  }

  private pluck(freq: number, startTime: number, duration: number, vol: number, bus: Bus): void {
    const env = this.envelope(startTime, 0.006, duration, vol, [bus.dry]);
    this.osc('triangle', freq, startTime, duration, this.filter('lowpass', 1600, env), env);
  }

  private playSoftDrum(kind: 'kick' | 'hat', startTime: number, vol: number, bus: Bus): void {
    if (kind === 'kick') {
      const env = this.envelope(startTime, 0.004, 0.07, vol, [bus.dry]);
      this.osc('triangle', 105, startTime, 0.07, env, env)
        .frequency.exponentialRampToValueAtTime(42, startTime + 0.07);
      return;
    }
    const env = this.envelope(startTime, 0.002, 0.022, vol, [bus.dry]);
    const source = this.ctx!.createBufferSource();
    source.buffer = this.noise;
    source.connect(this.filter('bandpass', 3200, env));
    source.start(startTime);
    source.stop(startTime + 0.03);
    source.onended = () => {
      source.disconnect();
      env.disconnect();
    };
  }
}
