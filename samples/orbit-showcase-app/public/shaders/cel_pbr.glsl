precision highp float;

uniform vec3 uLightDir;
uniform vec3 uBaseColor;
uniform vec3 uRimColor;
uniform float uSteps;

varying vec3 vNormal;
varying vec3 vViewDir;

void main() {
  vec3 n = normalize(vNormal);
  float diffuse = max(dot(n, normalize(uLightDir)), 0.0);
  float banded = floor(diffuse * uSteps) / uSteps;

  float rim = pow(1.0 - max(dot(n, normalize(vViewDir)), 0.0), 3.0);
  rim = smoothstep(0.55, 0.75, rim);

  vec3 color = uBaseColor * (0.25 + 0.75 * banded) + uRimColor * rim;
  gl_FragColor = vec4(color, 1.0);
}
