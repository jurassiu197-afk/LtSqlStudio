'use strict';

/* =====================================================================
   Registracijos laukų taisyklės. Tos pačios taisyklės yra ir serveryje
   (Services/AuthService.cs) – čia jos tik leidžia klaidą parodyti
   vartotojui rašant. Galutinė patikra visada atliekama serveryje.
   ===================================================================== */

export const LIMITS = { usernameMin: 3, usernameMax: 24, emailMax: 190, passwordMin: 8, passwordMax: 128 };

const USERNAME_RX = /^[A-Za-z][A-Za-z0-9_.-]{2,23}$/;
const EMAIL_RX = /^[^@\s]+@[^@\s]+\.[^@\s]{2,}$/;
const RESERVED = ['admin', 'administrator', 'administratorius', 'root', 'system', 'support', 'moderator', 'ltsql'];
const COMMON = [
  'password', 'password1', 'password123', 'passw0rd', '12345678', '123456789', '1234567890',
  'qwerty123', 'qwertyuiop', 'iloveyou', 'admin123', 'letmein123', 'welcome123',
  'slaptazodis', 'slaptazodis1', 'slaptazodis123', 'labas123', 'labaslabas', 'lietuva123',
  'abcd1234', 'abc12345', '11111111', '00000000',
];

/** Kiekviena taisyklė: ar slaptažodis ją tenkina (rodoma sąraše po lauku). */
export function passwordChecks(password) {
  return [
    { id: 'len', label: `Bent ${LIMITS.passwordMin} simboliai`, ok: password.length >= LIMITS.passwordMin },
    { id: 'lower', label: 'Mažoji raidė', ok: /\p{Ll}/u.test(password) },
    { id: 'upper', label: 'Didžioji raidė', ok: /\p{Lu}/u.test(password) },
    { id: 'digit', label: 'Skaičius', ok: /\p{Nd}/u.test(password) },
  ];
}

/** 0–4: silpnas, vidutinis, geras, stiprus. */
export function passwordStrength(password) {
  if (!password) return 0;
  const checks = passwordChecks(password).filter((c) => c.ok).length;
  let score = checks;
  if (password.length >= 12) score += 1;
  if (/[^\p{L}\p{Nd}]/u.test(password)) score += 1;
  if (checks < 4) return Math.min(2, Math.ceil(checks / 2));
  return Math.min(4, Math.max(2, score - 2));
}

export const strengthLabels = ['', 'Silpnas', 'Vidutinis', 'Geras', 'Stiprus'];

export const rules = {
  username(value, { first = false } = {}) {
    const v = value.trim();
    if (!v) return 'Įveskite vartotojo vardą.';
    if (v.length < LIMITS.usernameMin) return `Vartotojo vardas turi būti bent ${LIMITS.usernameMin} simbolių.`;
    if (v.length > LIMITS.usernameMax) return `Vartotojo vardas gali būti ne ilgesnis nei ${LIMITS.usernameMax} simboliai.`;
    if (!USERNAME_RX.test(v)) return 'Pradėkite raide; leidžiamos lotyniškos raidės, skaičiai, taškas, brūkšnelis ir pabraukimas.';
    if (!first && RESERVED.includes(v.toLowerCase())) return 'Šis vartotojo vardas rezervuotas.';
    return null;
  },

  email(value) {
    const v = value.trim();
    if (!v) return 'Įveskite el. paštą.';
    if (v.length > LIMITS.emailMax) return `El. paštas per ilgas (daugiausia ${LIMITS.emailMax} simbolių).`;
    if (!EMAIL_RX.test(v)) return 'Įveskite teisingą el. pašto adresą, pvz., vardas@pastas.lt.';
    return null;
  },

  password(value, username = '', email = '') {
    if (!value) return 'Įveskite slaptažodį.';
    if (value.length < LIMITS.passwordMin) return `Slaptažodis turi būti bent ${LIMITS.passwordMin} simbolių.`;
    if (value.length > LIMITS.passwordMax) return `Slaptažodis per ilgas (daugiausia ${LIMITS.passwordMax} simbolių).`;
    if (!/\p{Ll}/u.test(value)) return 'Slaptažodyje turi būti bent viena mažoji raidė.';
    if (!/\p{Lu}/u.test(value)) return 'Slaptažodyje turi būti bent viena didžioji raidė.';
    if (!/\p{Nd}/u.test(value)) return 'Slaptažodyje turi būti bent vienas skaičius.';

    const user = username.trim().toLowerCase();
    if (user.length >= LIMITS.usernameMin && value.toLowerCase().includes(user)) {
      return 'Slaptažodyje neturi būti jūsų vartotojo vardo.';
    }

    const mailName = email.includes('@') ? email.slice(0, email.indexOf('@')).trim().toLowerCase() : '';
    if (mailName.length >= 4 && value.toLowerCase().includes(mailName)) {
      return 'Slaptažodyje neturi būti jūsų el. pašto pradžios.';
    }

    if (COMMON.includes(value.toLowerCase())) return 'Šis slaptažodis per paprastas ir dažnai naudojamas. Pasirinkite sudėtingesnį.';
    return null;
  },

  confirm(value, password) {
    if (!value) return 'Pakartokite slaptažodį.';
    if (value !== password) return 'Slaptažodžiai nesutampa.';
    return null;
  },
};
