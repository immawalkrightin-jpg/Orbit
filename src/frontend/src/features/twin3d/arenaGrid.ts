import * as THREE from 'three';

export const BASE_ARENA_RADIUS = 5.6;
export const MAX_ARENA_RADIUS = 16;

const RIPPLE_SECONDS = 1.15;
const GUIDE_FRACTIONS = [0.25, 0.5, 0.75];
const SPOKE_COUNT = 12;

export type ArenaResizeDirection = 'expand' | 'shrink';

export function computeTargetRadius(nodeCount: number): number {
  const raw = nodeCount <= 3 ? BASE_ARENA_RADIUS : BASE_ARENA_RADIUS + (nodeCount - 3) * 1.15;
  return Math.min(MAX_ARENA_RADIUS, Math.max(BASE_ARENA_RADIUS, raw));
}

function flatRing(inner: number, segments: number, material: THREE.Material, y: number): THREE.Mesh {
  const mesh = new THREE.Mesh(new THREE.RingGeometry(inner, 1, segments), material);
  mesh.rotation.x = -Math.PI / 2;
  mesh.position.y = y;
  return mesh;
}

function ringMaterial(color: number, opacity: number, additive: boolean): THREE.MeshBasicMaterial {
  return new THREE.MeshBasicMaterial({
    color,
    transparent: true,
    opacity,
    depthWrite: false,
    side: THREE.DoubleSide,
    blending: additive ? THREE.AdditiveBlending : THREE.NormalBlending,
    polygonOffset: true,
    polygonOffsetFactor: -1,
    polygonOffsetUnits: -1,
  });
}

export class ArenaGrid {
  readonly group = new THREE.Group();

  private currentRadius = BASE_ARENA_RADIUS;
  private targetRadius = BASE_ARENA_RADIUS;
  private readonly disc: THREE.Mesh;
  private readonly boundary: THREE.Mesh;
  private readonly boundaryGlow: THREE.Mesh;
  private readonly guides: { mesh: THREE.Mesh; fraction: number }[] = [];
  private readonly spokes: THREE.LineSegments;
  private readonly ripple: THREE.Mesh;
  private rippleAge = 1;
  private rippleFrom = 0;
  private rippleTo = 0;

  constructor() {
    this.group.name = 'ArenaGrid';

    this.disc = new THREE.Mesh(
      new THREE.CircleGeometry(1, 128),
      new THREE.MeshLambertMaterial({ color: 0x0e1524 }),
    );
    this.disc.rotation.x = -Math.PI / 2;
    this.disc.name = 'ArenaFloor';
    this.group.add(this.disc);

    GUIDE_FRACTIONS.forEach((fraction) => {
      const mesh = flatRing(0.992, 128, ringMaterial(0x2a3a5a, 0.6, false), 0.008);
      this.guides.push({ mesh, fraction });
      this.group.add(mesh);
    });

    const spokePositions: number[] = [];
    for (let i = 0; i < SPOKE_COUNT; i += 1) {
      const angle = (i / SPOKE_COUNT) * Math.PI * 2;
      spokePositions.push(Math.cos(angle) * 0.06, 0, Math.sin(angle) * 0.06, Math.cos(angle), 0, Math.sin(angle));
    }
    const spokeGeometry = new THREE.BufferGeometry();
    spokeGeometry.setAttribute('position', new THREE.Float32BufferAttribute(spokePositions, 3));
    this.spokes = new THREE.LineSegments(
      spokeGeometry,
      new THREE.LineBasicMaterial({ color: 0x22304d, transparent: true, opacity: 0.55 }),
    );
    this.spokes.position.y = 0.012;
    this.group.add(this.spokes);

    this.boundary = flatRing(0.975, 160, ringMaterial(0x2de2c0, 0.85, true), 0.016);
    this.boundaryGlow = flatRing(0.9, 160, ringMaterial(0x2de2c0, 0.14, true), 0.014);
    this.group.add(this.boundaryGlow, this.boundary);

    this.ripple = flatRing(0.96, 160, ringMaterial(0x2de2c0, 0, true), 0.02);
    this.ripple.visible = false;
    this.group.add(this.ripple);

    this.applyScales();
  }

  setNodeCount(count: number): ArenaResizeDirection | null {
    const next = computeTargetRadius(count);
    if (Math.abs(next - this.targetRadius) < 1e-3) return null;
    const direction: ArenaResizeDirection = next > this.targetRadius ? 'expand' : 'shrink';
    const color = direction === 'expand' ? 0x2de2c0 : 0xffb454;
    (this.ripple.material as THREE.MeshBasicMaterial).color.setHex(color);
    if (direction === 'expand') {
      this.rippleFrom = 0.8;
      this.rippleTo = next + 0.3;
    } else {
      this.rippleFrom = this.currentRadius;
      this.rippleTo = 0.8;
    }
    this.rippleAge = 0;
    this.ripple.visible = true;
    this.targetRadius = next;
    return direction;
  }

  update(dt: number, elapsed: number): void {
    const ease = 1 - Math.exp(-dt * 3.5);
    this.currentRadius += (this.targetRadius - this.currentRadius) * ease;
    if (Math.abs(this.targetRadius - this.currentRadius) < 1e-3) this.currentRadius = this.targetRadius;
    this.applyScales();

    (this.boundary.material as THREE.MeshBasicMaterial).opacity = 0.75 + 0.1 * Math.sin(elapsed * 1.6);

    if (this.rippleAge < 1) {
      this.rippleAge = Math.min(1, this.rippleAge + dt / RIPPLE_SECONDS);
      const t = 1 - Math.pow(1 - this.rippleAge, 3);
      const radius = this.rippleFrom + (this.rippleTo - this.rippleFrom) * t;
      this.ripple.scale.set(radius, radius, 1);
      (this.ripple.material as THREE.MeshBasicMaterial).opacity = 0.85 * Math.pow(1 - this.rippleAge, 1.5);
      if (this.rippleAge >= 1) this.ripple.visible = false;
    }
  }

  getCurrentRadius(): number {
    return this.currentRadius;
  }

  getTargetRadius(): number {
    return this.targetRadius;
  }

  dispose(): void {
    this.group.traverse((object) => {
      const target = object as THREE.Mesh;
      if (target.geometry) target.geometry.dispose();
      if (!target.material) return;
      const materials = Array.isArray(target.material) ? target.material : [target.material];
      materials.forEach((material) => material.dispose());
    });
  }

  private applyScales(): void {
    const radius = this.currentRadius;
    this.disc.scale.set(radius, radius, 1);
    this.boundary.scale.set(radius, radius, 1);
    this.boundaryGlow.scale.set(radius, radius, 1);
    this.guides.forEach(({ mesh, fraction }) => mesh.scale.set(radius * fraction, radius * fraction, 1));
    this.spokes.scale.set(radius, 1, radius);
  }
}
