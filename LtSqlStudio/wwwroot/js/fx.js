'use strict';

import { prefersReducedMotion, h } from './core.js';

/* =====================================================================
   Vaizdo efektai: banguojanti jūra su gintaro blyksniais (fonas),
   skaičių „užsisukimas“, šviesos dėmė po pele ir paspaudimo bangelė.
   Viskas sustoja, kai kortelė paslėpta, ir išjungiama, jei
   operacinėje sistemoje pasirinktas sumažintas judėjimas.
   ===================================================================== */

/** Animuotas fonas: trys bangų sluoksniai ir kylantys gintaro blyksniai. */
export function startSea(canvas) {
  const ctx = canvas.getContext('2d');
  const mouse = { x: 0.5, y: 0.5, tx: 0.5, ty: 0.5 };
  const reduce = prefersReducedMotion();

  let width = 0;
  let height = 0;
  let dpr = 1;
  let time = 0;
  let last = 0;
  let raf = 0;
  let motes = [];
  let rgb = { tide: '98,201,196', amber: '244,166,42' };

  const waves = [
    { amp: 26, freq: 0.0042, speed: 0.55, base: 0.80, alpha: 0.075, phase: 0 },
    { amp: 20, freq: 0.0061, speed: -0.42, base: 0.86, alpha: 0.085, phase: 2.1 },
    { amp: 14, freq: 0.0088, speed: 0.33, base: 0.92, alpha: 0.10, phase: 4.2 },
  ];

  function readColors() {
    const styles = getComputedStyle(document.documentElement);
    rgb = {
      tide: styles.getPropertyValue('--tide-rgb').trim() || rgb.tide,
      amber: styles.getPropertyValue('--amber-rgb').trim() || rgb.amber,
    };
  }

  function resize() {
    dpr = Math.min(window.devicePixelRatio || 1, 2);
    width = window.innerWidth;
    height = window.innerHeight;
    canvas.width = Math.round(width * dpr);
    canvas.height = Math.round(height * dpr);
    canvas.style.width = width + 'px';
    canvas.style.height = height + 'px';
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

    const count = Math.max(18, Math.min(64, Math.round((width * height) / 28000)));
    motes = Array.from({ length: count }, () => spawn(true));
    draw(0);
  }

  function spawn(anywhere) {
    return {
      x: Math.random() * width,
      y: anywhere ? Math.random() * height : height + 10,
      r: 0.7 + Math.random() * 1.9,
      z: 0.25 + Math.random() * 0.75,        // gylis: tolimesni blyksniai juda lėčiau
      vy: 0.10 + Math.random() * 0.32,
      sway: Math.random() * Math.PI * 2,
      twinkle: Math.random() * Math.PI * 2,
    };
  }

  function drawWave(wave, t) {
    ctx.beginPath();
    ctx.moveTo(0, height);
    for (let x = 0; x <= width + 8; x += 8) {
      const y = height * wave.base
        + Math.sin(x * wave.freq + t * wave.speed + wave.phase) * wave.amp
        + Math.sin(x * wave.freq * 2.3 - t * wave.speed * 0.7) * wave.amp * 0.35
        + (mouse.y - 0.5) * 14;
      ctx.lineTo(x, y);
    }
    ctx.lineTo(width, height);
    ctx.closePath();

    const gradient = ctx.createLinearGradient(0, height * (wave.base - 0.08), 0, height);
    gradient.addColorStop(0, `rgba(${rgb.tide}, ${wave.alpha})`);
    gradient.addColorStop(1, `rgba(${rgb.tide}, 0)`);
    ctx.fillStyle = gradient;
    ctx.fill();

    // Plona šviesi bangos viršutinė linija
    ctx.beginPath();
    for (let x = 0; x <= width + 8; x += 8) {
      const y = height * wave.base
        + Math.sin(x * wave.freq + t * wave.speed + wave.phase) * wave.amp
        + Math.sin(x * wave.freq * 2.3 - t * wave.speed * 0.7) * wave.amp * 0.35
        + (mouse.y - 0.5) * 14;
      if (x === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = `rgba(${rgb.tide}, ${wave.alpha * 2.4})`;
    ctx.lineWidth = 1;
    ctx.stroke();
  }

  function drawMotes(t, dt) {
    for (const m of motes) {
      m.y -= m.vy * m.z * dt * 0.06;
      m.x += Math.sin(t * 0.6 + m.sway) * 0.12 * m.z;
      if (m.y < -12) Object.assign(m, spawn(false), { x: Math.random() * width });

      const px = m.x + (mouse.x - 0.5) * 36 * m.z;
      const py = m.y + (mouse.y - 0.5) * 20 * m.z;
      const glow = 0.45 + 0.55 * Math.sin(t * 1.4 + m.twinkle);

      ctx.beginPath();
      ctx.fillStyle = `rgba(${rgb.amber}, ${0.07 * glow * m.z})`;
      ctx.arc(px, py, m.r * 5, 0, Math.PI * 2);
      ctx.fill();

      ctx.beginPath();
      ctx.fillStyle = `rgba(${rgb.amber}, ${(0.35 + 0.5 * glow) * m.z})`;
      ctx.arc(px, py, m.r, 0, Math.PI * 2);
      ctx.fill();
    }
  }

  function draw(dt) {
    ctx.clearRect(0, 0, width, height);
    for (const wave of waves) drawWave(wave, time);
    drawMotes(time, dt);
  }

  function frame(now) {
    raf = requestAnimationFrame(frame);
    if (now - last < 32) return; // apie 30 kadrų per sekundę
    const dt = Math.min(64, now - last);
    last = now;
    time += dt / 1000;
    mouse.x += (mouse.tx - mouse.x) * 0.04;
    mouse.y += (mouse.ty - mouse.y) * 0.04;
    draw(dt);
  }

  function play() {
    if (reduce || raf) return;
    last = performance.now();
    raf = requestAnimationFrame(frame);
  }

  function pause() {
    cancelAnimationFrame(raf);
    raf = 0;
  }

  window.addEventListener('resize', resize);
  window.addEventListener('pointermove', (e) => {
    mouse.tx = e.clientX / Math.max(1, width);
    mouse.ty = e.clientY / Math.max(1, height);
  }, { passive: true });
  document.addEventListener('visibilitychange', () => (document.hidden ? pause() : play()));
  window.addEventListener('themechange', () => { readColors(); if (reduce) draw(0); });

  readColors();
  resize();
  play();
}

/** Skaičius „užsisuka“ iki galutinės reikšmės. */
export function countUp(element, target, { duration = 900, format = (n) => String(Math.round(n)) } = {}) {
  if (prefersReducedMotion() || !Number.isFinite(target) || target === 0) {
    element.textContent = format(target);
    return;
  }

  const started = performance.now();
  const step = (now) => {
    const progress = Math.min(1, (now - started) / duration);
    const eased = 1 - Math.pow(1 - progress, 3);
    element.textContent = format(target * eased);
    if (progress < 1 && element.isConnected) requestAnimationFrame(step);
    else element.textContent = format(target);
  };
  requestAnimationFrame(step);
}

/** Šviesos dėmė, sekanti pelę per elementą (kortelėms). */
export function spotlight(element) {
  element.addEventListener('pointermove', (e) => {
    const rect = element.getBoundingClientRect();
    element.style.setProperty('--mx', `${e.clientX - rect.left}px`);
    element.style.setProperty('--my', `${e.clientY - rect.top}px`);
  });
  return element;
}

/** Bendri efektai visam puslapiui: bangelė paspaudus pagrindinį mygtuką. */
export function initGlobalFx() {
  if (prefersReducedMotion()) return;

  document.addEventListener('pointerdown', (e) => {
    const button = e.target instanceof Element ? e.target.closest('.btn.primary, .btn.danger') : null;
    if (!button || button.disabled) return;

    const rect = button.getBoundingClientRect();
    const size = Math.max(rect.width, rect.height) * 1.6;
    const ripple = h('span', { class: 'ripple', 'aria-hidden': 'true' });
    ripple.style.width = ripple.style.height = size + 'px';
    ripple.style.left = e.clientX - rect.left - size / 2 + 'px';
    ripple.style.top = e.clientY - rect.top - size / 2 + 'px';
    button.append(ripple);
    ripple.addEventListener('animationend', () => ripple.remove());
  });
}
