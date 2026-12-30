import * as THREE from './vendor/three.module.min.js';
import { OrbitControls } from './vendor/OrbitControls.js';
import { GLTFLoader } from './vendor/GLTFLoader.js';

const canvas = document.getElementById('viewport');
const overlay = document.getElementById('overlay');
const overlayText = document.getElementById('overlay-text');

const postToHost = (msg) => {
  if (window.chrome?.webview?.postMessage) {
    window.chrome.webview.postMessage(msg);
  }
};

const showOverlay = (text) => {
  overlayText.textContent = text;
  overlay.classList.remove('hidden');
};

const hideOverlay = () => overlay.classList.add('hidden');

// ---- 渲染器与场景 ----
const renderer = new THREE.WebGLRenderer({
  canvas,
  antialias: true,
  alpha: true,
  preserveDrawingBuffer: false,
  powerPreference: 'high-performance',
});
renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
renderer.setSize(window.innerWidth, window.innerHeight);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 0.90;

canvas.addEventListener('webglcontextlost', (e) => {
  e.preventDefault();
  showOverlay('WebGL 图形上下文已丢失，请尝试重新打开 3D 预览窗口');
  postToHost({ type: 'error', message: 'WebGL 上下文丢失' });
});

const scene = new THREE.Scene();

const camera = new THREE.PerspectiveCamera(36, window.innerWidth / window.innerHeight, 0.05, 80);
camera.position.set(4.1, 1.55, 4.3);

const controls = new OrbitControls(camera, canvas);
controls.enableDamping = true;
controls.dampingFactor = 0.07;
controls.minDistance = 1.6;
controls.maxDistance = 14;
controls.maxPolarAngle = Math.PI * 0.495;
controls.target.set(0, 0.58, 0);

// ---- 程序化 PMREM 展厅柔光箱环境（明亮渐变穹顶 + 环绕柔光板，消除死黑阴影过渡） ----
function buildStudioEnvironment() {
  const pmrem = new THREE.PMREMGenerator(renderer);
  const envScene = new THREE.Scene();

  const domeCanvas = document.createElement('canvas');
  domeCanvas.width = 4;
  domeCanvas.height = 256;
  const ctx = domeCanvas.getContext('2d');
  const grad = ctx.createLinearGradient(0, 0, 0, 256);
  grad.addColorStop(0.0, '#bcc4d2');
  grad.addColorStop(0.35, '#96a0b0');
  grad.addColorStop(0.55, '#727c8c');
  grad.addColorStop(1.0, '#424a56');
  ctx.fillStyle = grad;
  ctx.fillRect(0, 0, 4, 256);
  const domeTex = new THREE.CanvasTexture(domeCanvas);
  domeTex.colorSpace = THREE.SRGBColorSpace;
  const dome = new THREE.Mesh(
    new THREE.SphereGeometry(22, 32, 16),
    new THREE.MeshBasicMaterial({ map: domeTex, side: THREE.BackSide })
  );
  envScene.add(dome);

  const addPanel = (w, h, color, intensity, pos, lookAt = [0, 0, 0]) => {
    const geo = new THREE.PlaneGeometry(w, h);
    const mat = new THREE.MeshBasicMaterial({
      color: new THREE.Color(color).multiplyScalar(intensity),
      side: THREE.DoubleSide,
    });
    const m = new THREE.Mesh(geo, mat);
    m.position.set(...pos);
    m.lookAt(...lookAt);
    envScene.add(m);
  };

  // 顶部主柔光箱 + 左右环绕灯条 + 前后补光
  addPanel(12, 6, 0xffffff, 1.25, [0, 7, 0]);
  addPanel(16, 3.2, 0xf2f6ff, 1.05, [7.5, 3.6, 0]);
  addPanel(16, 3.2, 0xfff8f0, 1.0, [-7.5, 3.6, 0]);
  addPanel(10, 3.0, 0xffffff, 0.95, [0, 3.0, 8.5]);
  addPanel(10, 3.0, 0xe8f0ff, 0.9, [0, 3.2, -8.5]);

  const rt = pmrem.fromScene(envScene, 0.05);
  pmrem.dispose();
  domeTex.dispose();
  envScene.traverse((obj) => {
    if (obj.geometry) obj.geometry.dispose();
    if (obj.material) obj.material.dispose();
  });
  return rt.texture;
}

scene.environment = buildStudioEnvironment();

const keyLight = new THREE.DirectionalLight(0xffffff, 0.95);
keyLight.position.set(5, 8, 6);
scene.add(keyLight);

const fillLight = new THREE.DirectionalLight(0xeef4ff, 0.65);
fillLight.position.set(-6, 5, -5);
scene.add(fillLight);

const rimLight = new THREE.DirectionalLight(0xfff8f0, 0.38);
rimLight.position.set(-5, 4, 6);
scene.add(rimLight);

const hemiLight = new THREE.HemisphereLight(0xf2f6fc, 0x525a68, 0.62);
scene.add(hemiLight);

// 地面软接触阴影圆盘
function createShadowGround() {
  const s = 256;
  const c = document.createElement('canvas');
  c.width = s;
  c.height = s;
  const ctx = c.getContext('2d');
  const grad = ctx.createRadialGradient(s / 2, s / 2, s * 0.08, s / 2, s / 2, s * 0.5);
  grad.addColorStop(0, 'rgba(0,0,0,0.48)');
  grad.addColorStop(0.55, 'rgba(0,0,0,0.16)');
  grad.addColorStop(1, 'rgba(0,0,0,0)');
  ctx.fillStyle = grad;
  ctx.fillRect(0, 0, s, s);
  const tex = new THREE.CanvasTexture(c);
  const mesh = new THREE.Mesh(
    new THREE.PlaneGeometry(7.2, 7.2),
    new THREE.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false })
  );
  mesh.rotation.x = -Math.PI / 2;
  mesh.position.y = 0.002;
  return mesh;
}
const shadowPlane = createShadowGround();
scene.add(shadowPlane);

// ---- 状态与加载 ----
const gltfLoader = new GLTFLoader();
const texLoader = new THREE.TextureLoader();
texLoader.setCrossOrigin('anonymous');

let currentCarSlug = '';
let currentRoot = null;
let currentBodyTex = null;
let currentGlassTex = null;
let currentCarSize = new THREE.Vector3(2.0, 1.3, 4.6);
let loadToken = 0;

function setTheme(theme) {
  const isLight = String(theme).toLowerCase() === 'light';
  document.body.classList.toggle('theme-light', isLight);
  document.body.classList.toggle('theme-dark', !isLight);
  hemiLight.groundColor.setHex(isLight ? 0x9aa4b4 : 0x48505e);
  renderer.toneMappingExposure = isLight ? 0.88 : 0.92;
  requestRender();
}

const MATERIAL_TEXTURE_SLOTS = [
  'map',
  'normalMap',
  'roughnessMap',
  'metalnessMap',
  'emissiveMap',
  'aoMap',
  'alphaMap',
  'bumpMap',
];

function disposeMaterial(mat, keepTextures, disposedMats, disposedMaps) {
  if (!mat || disposedMats.has(mat)) return;
  disposedMats.add(mat);

  for (const slot of MATERIAL_TEXTURE_SLOTS) {
    const tex = mat[slot];
    if (tex && !keepTextures.has(tex) && !disposedMaps.has(tex)) {
      disposedMaps.add(tex);
      tex.dispose();
    }
  }
  mat.dispose();
}

function disposeObject(obj) {
  if (!obj) return;
  const keepTextures = new Set();
  if (currentBodyTex) keepTextures.add(currentBodyTex);
  if (currentGlassTex) keepTextures.add(currentGlassTex);
  const disposedMats = new Set();
  const disposedMaps = new Set();

  obj.traverse((child) => {
    if (child.geometry) child.geometry.dispose();
    if (child.material) {
      const mats = Array.isArray(child.material) ? child.material : [child.material];
      for (const m of mats) {
        disposeMaterial(m, keepTextures, disposedMats, disposedMaps);
      }
    }
  });
}

function loadTextureSafe(url) {
  return new Promise((resolve) => {
    if (!url) return resolve(null);
    texLoader.load(
      url,
      (tex) => {
        tex.colorSpace = THREE.SRGBColorSpace;
        tex.flipY = false; // glTF UV 顶向下
        tex.wrapS = THREE.ClampToEdgeWrapping;
        tex.wrapT = THREE.ClampToEdgeWrapping;
        tex.anisotropy = Math.min(8, renderer.capabilities.getMaxAnisotropy());
        resolve(tex);
      },
      undefined,
      () => {
        postToHost({ type: 'error', message: '贴图加载失败: ' + url });
        resolve(null);
      }
    );
  });
}

function buildRoleMaterial(role, baseColorHex, secondaryColorHex, finishCode, bodyTex, glassTex) {
  const baseColor = new THREE.Color(baseColorHex || '#d8dde6');

  if (role === 'BodyPaint' || role === 'BodyLivery') {
    const hasSecondary = Boolean(secondaryColorHex);
    const secondaryColor = hasSecondary ? new THREE.Color(secondaryColorHex) : baseColor.clone();
    const isMatte = finishCode === 3 || finishCode === 52;
    const mat = new THREE.MeshPhysicalMaterial({
      color: baseColor,
      metalness: isMatte ? 0.08 : (hasSecondary ? 0.52 : 0.34),
      roughness: isMatte ? 0.58 : (hasSecondary ? 0.24 : 0.22),
      clearcoat: isMatte ? 0.12 : 0.92,
      clearcoatRoughness: isMatte ? 0.45 : 0.06,
      envMapIntensity: isMatte ? 0.72 : 0.95,
    });
    if (bodyTex || hasSecondary) {
      mat.onBeforeCompile = (shader) => {
        shader.uniforms.uBodyLivery = { value: bodyTex };
        shader.uniforms.uHasBodyLivery = { value: bodyTex ? 1.0 : 0.0 };
        shader.uniforms.uSecondaryColor = { value: secondaryColor };
        shader.uniforms.uHasSecondary = { value: hasSecondary ? 1.0 : 0.0 };
        shader.vertexShader = shader.vertexShader
          .replace('#include <common>', '#include <common>\nvarying vec2 vFh6Uv;')
          .replace('#include <uv_vertex>', '#include <uv_vertex>\nvFh6Uv = uv;');
        shader.fragmentShader = shader.fragmentShader
          .replace(
            '#include <common>',
            '#include <common>\nuniform sampler2D uBodyLivery;\nuniform float uHasBodyLivery;\nuniform vec3 uSecondaryColor;\nuniform float uHasSecondary;\nvarying vec2 vFh6Uv;'
          )
          .replace(
            '#include <color_fragment>',
            `#include <color_fragment>
             if (uHasSecondary > 0.5) {
               vec3 fh6V = normalize(vViewPosition);
               vec3 fh6N = normalize(vNormal);
               float fh6NdotV = clamp(abs(dot(fh6N, fh6V)), 0.0, 1.0);
               float fh6Flop = smoothstep(0.18, 0.88, 1.0 - fh6NdotV);
               diffuseColor.rgb = mix(diffuseColor.rgb, uSecondaryColor, fh6Flop * 0.82);
             }
             float fh6DecalAlpha = 0.0;
             if (uHasBodyLivery > 0.5 && vFh6Uv.x >= 0.0 && vFh6Uv.x <= 1.0 && vFh6Uv.y >= 0.0 && vFh6Uv.y <= 1.0) {
               vec4 decal = texture2D(uBodyLivery, vFh6Uv);
               diffuseColor.rgb = mix(diffuseColor.rgb, decal.rgb, decal.a);
               fh6DecalAlpha = decal.a;
             }`
          )
          .replace(
            '#include <metalnessmap_fragment>',
            `#include <metalnessmap_fragment>
             metalnessFactor = mix(metalnessFactor, 0.04, fh6DecalAlpha);`
          );
      };
      mat.customProgramCacheKey = () => 'fh6-body-livery-v4-' + (bodyTex ? 't' : 'n') + (hasSecondary ? 's' : 'p');
    }
    return mat;
  }

  if (role === 'Glass') {
    const mat = new THREE.MeshPhysicalMaterial({
      color: new THREE.Color(0x10161e),
      metalness: 0.1,
      roughness: 0.05,
      clearcoat: 1.0,
      clearcoatRoughness: 0.04,
      transparent: true,
      opacity: 0.48,
      envMapIntensity: 1.3,
    });
    if (glassTex) {
      mat.onBeforeCompile = (shader) => {
        shader.uniforms.uGlassLivery = { value: glassTex };
        shader.vertexShader = shader.vertexShader
          .replace('#include <common>', '#include <common>\nvarying vec2 vFh6GlassUv;')
          .replace('#include <uv_vertex>', '#include <uv_vertex>\nvFh6GlassUv = uv;');
        shader.fragmentShader = shader.fragmentShader
          .replace('#include <common>', '#include <common>\nuniform sampler2D uGlassLivery;\nvarying vec2 vFh6GlassUv;')
          .replace(
            '#include <color_fragment>',
            `#include <color_fragment>
             float fh6GlassDecalAlpha = 0.0;
             if (vFh6GlassUv.x > 1.0 && vFh6GlassUv.x <= 2.0 && vFh6GlassUv.y >= 0.0 && vFh6GlassUv.y <= 1.0) {
               vec2 guv = vec2(vFh6GlassUv.x - 1.0, vFh6GlassUv.y);
               vec4 gdec = texture2D(uGlassLivery, guv);
               diffuseColor.rgb = mix(diffuseColor.rgb, gdec.rgb, gdec.a);
               diffuseColor.a = mix(diffuseColor.a, 1.0, gdec.a);
               fh6GlassDecalAlpha = gdec.a;
             }`
          )
          .replace(
            '#include <roughnessmap_fragment>',
            `#include <roughnessmap_fragment>
             roughnessFactor = mix(roughnessFactor, 0.22, fh6GlassDecalAlpha);`
          )
          .replace(
            '#include <metalnessmap_fragment>',
            `#include <metalnessmap_fragment>
             metalnessFactor = mix(metalnessFactor, 0.02, fh6GlassDecalAlpha);`
          );
      };
      mat.customProgramCacheKey = () => 'fh6-glass-livery-v3';
    }
    return mat;
  }

  if (role === 'Chrome') {
    return new THREE.MeshStandardMaterial({ color: 0xe6e8ee, metalness: 0.98, roughness: 0.08 });
  }
  if (role === 'Rim') {
    return new THREE.MeshStandardMaterial({ color: 0x848c9a, metalness: 0.86, roughness: 0.24, envMapIntensity: 0.95 });
  }
  if (role === 'Tire') {
    return new THREE.MeshStandardMaterial({ color: 0x16181c, metalness: 0.02, roughness: 0.88 });
  }
  if (role === 'Light') {
    return new THREE.MeshStandardMaterial({ color: 0xdce6f5, metalness: 0.2, roughness: 0.14 });
  }
  if (role === 'Trim') {
    return new THREE.MeshStandardMaterial({ color: 0x15181e, metalness: 0.08, roughness: 0.72 });
  }
  if (role === 'Interior') {
    return new THREE.MeshStandardMaterial({ color: 0x1a1d24, metalness: 0.05, roughness: 0.78 });
  }
  return new THREE.MeshStandardMaterial({ color: 0x2a303c, metalness: 0.35, roughness: 0.52 });
}

async function loadScene(payload) {
  const token = ++loadToken;
  showOverlay('正在加载 3D 车模与贴纸…');
  currentCarSlug = payload.carSlug || '';

  const [bodyTex, glassTex, gltf] = await Promise.all([
    loadTextureSafe(payload.bodyTextureUrl),
    loadTextureSafe(payload.glassTextureUrl),
    gltfLoader.loadAsync(payload.modelUrl),
  ]);

  if (token !== loadToken) {
    bodyTex?.dispose();
    glassTex?.dispose();
    disposeObject(gltf.scene);
    return;
  }

  if (currentRoot) {
    scene.remove(currentRoot);
    disposeObject(currentRoot);
  }
  currentBodyTex?.dispose();
  currentGlassTex?.dispose();

  currentBodyTex = bodyTex;
  currentGlassTex = glassTex;

  const root = gltf.scene;
  const matCache = new Map();
  const replacedOrigMats = new Set();
  const reusedMaps = new Set();
  let meshCount = 0;
  root.traverse((obj) => {
    if (!obj.isMesh) return;
    meshCount++;
    const rawOrigMat = obj.material;
    const origMat = Array.isArray(rawOrigMat) ? rawOrigMat[0] : rawOrigMat;
    if (Array.isArray(rawOrigMat)) {
      for (const m of rawOrigMat) {
        if (m) replacedOrigMats.add(m);
      }
    } else if (rawOrigMat) {
      replacedOrigMats.add(rawOrigMat);
    }

    const role = origMat?.userData?.role || 'Other';

    if (role === 'Badge' && origMat?.map) {
      reusedMaps.add(origMat.map);
      const key = 'Badge:' + origMat.map.uuid;
      if (!matCache.has(key)) {
        origMat.map.colorSpace = THREE.SRGBColorSpace;
        origMat.map.anisotropy = Math.min(8, renderer.capabilities.getMaxAnisotropy());
        matCache.set(
          key,
          new THREE.MeshPhysicalMaterial({
            map: origMat.map,
            color: 0xffffff,
            metalness: 0.28,
            roughness: 0.22,
            clearcoat: 0.85,
            clearcoatRoughness: 0.08,
            envMapIntensity: 0.95,
            transparent: true,
            alphaTest: 0.08,
            depthWrite: true,
            polygonOffset: true,
            polygonOffsetFactor: -1,
            polygonOffsetUnits: -1,
            side: THREE.DoubleSide,
          })
        );
      }
      obj.material = matCache.get(key);
      return;
    }

    if (role === 'Badge') {
      if (!matCache.has('Badge:fallback')) {
        matCache.set(
          'Badge:fallback',
          new THREE.MeshStandardMaterial({ color: 0xc8ced8, metalness: 0.82, roughness: 0.22 })
        );
      }
      obj.material = matCache.get('Badge:fallback');
      return;
    }

    if (!matCache.has(role)) {
      matCache.set(role, buildRoleMaterial(role, payload.baseColor, payload.secondaryColor, payload.finishCode, bodyTex, glassTex));
    }
    obj.material = matCache.get(role);
  });

  // 释放 GLTFLoader 创建但已被自定义材质替换的原始材质及未复用纹理，避免 GPU 显存泄漏。
  const disposedOrigMats = new Set();
  const disposedOrigMaps = new Set();
  for (const m of replacedOrigMats) {
    disposeMaterial(m, reusedMaps, disposedOrigMats, disposedOrigMaps);
  }

  // 居中并落地
  const box = new THREE.Box3().setFromObject(root);
  const center = box.getCenter(new THREE.Vector3());
  const size = box.getSize(new THREE.Vector3());
  root.position.set(-center.x, -box.min.y, -center.z);
  currentCarSize = size;

  shadowPlane.scale.set(Math.max(1, size.x / 2.2), Math.max(1, size.z / 4.4), 1);

  scene.add(root);
  currentRoot = root;

  if (payload.camera) {
    camera.position.set(payload.camera.px, payload.camera.py, payload.camera.pz);
    controls.target.set(payload.camera.tx, payload.camera.ty, payload.camera.tz);
    controls.update();
  } else {
    applyCameraPreset('hero');
  }

  hideOverlay();
  requestRender();
  postToHost({
    type: 'loaded',
    carSlug: currentCarSlug,
    hasBodyTex: Boolean(bodyTex),
    hasGlassTex: Boolean(glassTex),
    meshCount,
  });
}

function applyCameraPreset(preset) {
  const maxDim = Math.max(currentCarSize.x, currentCarSize.z, 3.6);
  const h = Math.max(0.55, currentCarSize.y * 0.48);
  controls.target.set(0, h, 0);

  switch (preset) {
    case 'left':
      camera.position.set(maxDim * 1.15, h * 1.15, 0);
      break;
    case 'right':
      camera.position.set(-maxDim * 1.15, h * 1.15, 0);
      break;
    case 'front':
      camera.position.set(0, h * 1.15, maxDim * 1.18);
      break;
    case 'back':
      camera.position.set(0, h * 1.18, -maxDim * 1.18);
      break;
    case 'top':
      camera.position.set(0, maxDim * 1.4, 0.01);
      break;
    case 'hero':
    case 'reset':
    default:
      camera.position.set(maxDim * 0.85, h * 2.15, maxDim * 0.88);
      break;
  }
  controls.update();
  requestRender();
}

function captureCover670x376() {
  const w = 670;
  const h = 376;
  const oldAspect = camera.aspect;
  const oldSize = new THREE.Vector2();
  renderer.getSize(oldSize);
  const oldPixelRatio = renderer.getPixelRatio();

  renderer.setPixelRatio(1);
  renderer.setSize(w, h, false);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  renderer.render(scene, camera);

  const dataUrl = canvas.toDataURL('image/png');

  renderer.setPixelRatio(oldPixelRatio);
  renderer.setSize(oldSize.x, oldSize.y, false);
  camera.aspect = oldAspect;
  camera.updateProjectionMatrix();
  requestRender();

  postToHost({ type: 'coverCaptured', dataUrl });
}

// ---- 防抖保存车型视角 ----
let camSaveTimer = null;
controls.addEventListener('change', () => {
  requestRender();
  if (!currentCarSlug) return;
  clearTimeout(camSaveTimer);
  camSaveTimer = setTimeout(() => {
    postToHost({
      type: 'cameraChanged',
      carSlug: currentCarSlug,
      camera: {
        px: Number(camera.position.x.toFixed(3)),
        py: Number(camera.position.y.toFixed(3)),
        pz: Number(camera.position.z.toFixed(3)),
        tx: Number(controls.target.x.toFixed(3)),
        ty: Number(controls.target.y.toFixed(3)),
        tz: Number(controls.target.z.toFixed(3)),
      },
    });
  }, 450);
});

window.addEventListener('resize', () => {
  camera.aspect = window.innerWidth / window.innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(window.innerWidth, window.innerHeight);
  requestRender();
});

document.addEventListener('visibilitychange', () => {
  if (!document.hidden) {
    requestRender();
  }
});

window.chrome?.webview?.addEventListener('message', (event) => {
  const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
  if (!msg?.type) return;

  switch (msg.type) {
    case 'loadScene':
      loadScene(msg).catch((err) => {
        showOverlay('加载失败：' + (err?.message || err));
        postToHost({ type: 'error', message: String(err?.message || err) });
      });
      break;
    case 'setCameraPreset':
      applyCameraPreset(msg.preset);
      break;
    case 'setTheme':
      setTheme(msg.theme);
      break;
    case 'captureCover':
      captureCover670x376();
      break;
  }
});

// ---- 按需渲染调度（静止或页面隐藏时 0 FPS，避免空耗 GPU） ----
let rafId = 0;
let needsRender = false;

function renderFrame() {
  rafId = 0;
  if (document.hidden) {
    needsRender = true;
    return;
  }
  needsRender = false;
  const dampingMoved = controls.update();
  renderer.render(scene, camera);
  if (dampingMoved || needsRender) {
    requestRender();
  }
}

function requestRender() {
  needsRender = true;
  if (document.hidden || rafId !== 0) return;
  rafId = requestAnimationFrame(renderFrame);
}

requestRender();

postToHost({ type: 'ready' });
