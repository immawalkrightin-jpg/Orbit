import { useEffect, useState, type FormEvent } from 'react';
import { useOrbitAudio } from './orbitAudioContext';
import './introLogin.css';

export const SESSION_USER_KEY = 'orbit.session.user.v1';

const INTRO_MS = 2200;

export function getStoredOperator(): string | null {
  try {
    const value = window.sessionStorage.getItem(SESSION_USER_KEY);
    return value && value.trim() ? value : null;
  } catch {
    return null;
  }
}

export function clearStoredOperator(): void {
  try {
    window.sessionStorage.removeItem(SESSION_USER_KEY);
  } catch {
    /* storage unavailable — nothing to clear */
  }
}

export interface IntroLoginGateProps {
  onAuthenticated: (operator: string, startTutorial: boolean) => void;
}

type Role = 'Operator' | 'Instructor Demo';

const BOOT_LINES = [
  'orbit.core        mounting control plane',
  'orbit.signalr     warming telemetry channel',
  'orbit.scheduler   loading routing policies',
  'orbit.console     ready',
];

export function IntroLoginGate({ onAuthenticated }: IntroLoginGateProps) {
  const audio = useOrbitAudio();
  const [phase, setPhase] = useState<'intro' | 'login'>('intro');
  const [operator, setOperator] = useState('operator@orbit.local');
  const [passphrase, setPassphrase] = useState('orbit-demo');
  const [role, setRole] = useState<Role>('Operator');
  const [startFreshMission, setStartFreshMission] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [entering, setEntering] = useState(false);

  // Auto-advance, or skip via Escape / Space.
  useEffect(() => {
    if (phase !== 'intro') return undefined;
    const timer = window.setTimeout(() => setPhase('login'), INTRO_MS);
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape' || event.key === ' ' || event.code === 'Space') {
        event.preventDefault();
        setPhase('login');
      }
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.clearTimeout(timer);
      window.removeEventListener('keydown', onKey);
    };
  }, [phase]);

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (entering) return;
    const name = operator.trim();
    if (!name) {
      setError('Operator identity is required.');
      return;
    }
    if (passphrase.trim().length < 4) {
      setError('Passphrase must be at least 4 characters.');
      return;
    }
    setError(null);
    setEntering(true);

    try {
      window.sessionStorage.setItem(SESSION_USER_KEY, name);
    } catch {
      /* session storage blocked — the session simply won't survive a reload */
    }

    // Everything above is synchronous, so this call still runs inside the submit gesture
    // and the browser lets the AudioContext resume.
    const arming = audio.armOnEntry().catch(() => undefined);
    await arming;
    onAuthenticated(name, startFreshMission);
  };

  return (
    <div className="gate-root" role="dialog" aria-modal="true" aria-label="ORBIT sign in">
      <div className="gate-stage" data-phase={phase}>
        <div className="gate-emblem" aria-hidden="true">
          <svg viewBox="0 0 72 72" width="72" height="72">
            <circle className="gate-ring" cx="36" cy="36" r="34" />
            <g className="gate-orbit">
              <ellipse
                className="gate-orbit-path"
                cx="36" cy="36" rx="28.5" ry="12.3"
                transform="rotate(-28 36 36)"
              />
              <rect className="gate-orbit-node" x="53.4" y="18.6" width="8.4" height="8.4" rx="1.5" />
            </g>
            <rect className="gate-core" x="28.8" y="28.8" width="14.4" height="14.4" rx="3" />
            <rect className="gate-core-tick" x="34" y="34" width="4" height="4" rx="0.6" />
          </svg>
        </div>

        {phase === 'intro' ? (
          <>
            <ul className="gate-boot-log" aria-hidden="true">
              {BOOT_LINES.map((line, i) => (
                <li key={line} style={{ ['--i' as string]: i }}>
                  <b>&gt;</b>{line}
                </li>
              ))}
            </ul>
            <button type="button" className="gate-skip" onClick={() => setPhase('login')}>
              Skip intro
            </button>
          </>
        ) : (
          <form className="gate-login-card" onSubmit={(e) => void handleSubmit(e)} noValidate>
            <h1 className="gate-title">ORBIT CONTROL CONSOLE</h1>
            <p className="gate-sub">Sign in to launch the cluster workbench</p>

            <div className="gate-field">
              <label htmlFor="gate-operator">Operator</label>
              <input
                id="gate-operator"
                type="text"
                autoComplete="username"
                autoFocus
                value={operator}
                onChange={(e) => setOperator(e.target.value)}
              />
            </div>
            <div className="gate-field">
              <label htmlFor="gate-passphrase">Passphrase</label>
              <input
                id="gate-passphrase"
                type="password"
                autoComplete="current-password"
                value={passphrase}
                onChange={(e) => setPassphrase(e.target.value)}
              />
            </div>
            <div className="gate-field">
              <label htmlFor="gate-role">Mode</label>
              <select id="gate-role" value={role} onChange={(e) => setRole(e.target.value as Role)}>
                <option value="Operator">Operator</option>
                <option value="Instructor Demo">Instructor Demo</option>
              </select>
            </div>

            <label className="gate-check">
              <input
                type="checkbox"
                checked={startFreshMission}
                onChange={(e) => setStartFreshMission(e.target.checked)}
              />
              <span>Launch interactive empty-to-end tutorial on entry</span>
            </label>

            <p className="gate-audio-note">Audio starts automatically on entry — mute anytime in the topbar.</p>

            {error && <p className="gate-err" role="alert">{error}</p>}

            <button type="submit" className="gate-submit" disabled={entering}>
              Enter ORBIT
            </button>
          </form>
        )}
      </div>
    </div>
  );
}
