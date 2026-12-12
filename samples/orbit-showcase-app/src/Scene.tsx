import { Suspense, useRef } from 'react';
import { Canvas, useFrame, useLoader } from '@react-three/fiber';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import type { Group } from 'three';

const HERO_MODEL = '/models/showroom_hero.glb';

function Hero({ autoRotate }: { autoRotate: boolean }) {
  const group = useRef<Group>(null);
  const gltf = useLoader(GLTFLoader, HERO_MODEL);

  useFrame((_, delta) => {
    if (autoRotate && group.current) group.current.rotation.y += delta * 0.35;
  });

  return <primitive ref={group} object={gltf.scene} scale={1.2} />;
}

export default function Scene({ autoRotate = true }: { autoRotate?: boolean }) {
  return (
    <Canvas camera={{ position: [0, 2.2, 5], fov: 42 }} dpr={[1, 2]}>
      <color attach="background" args={['#0b0f17']} />
      <ambientLight intensity={0.6} />
      <directionalLight position={[4, 6, 3]} intensity={1.8} />
      <Suspense fallback={null}>
        <Hero autoRotate={autoRotate} />
      </Suspense>
    </Canvas>
  );
}
