'use strict';

import { h, api, openDialog, typeSelect, TYPES, recordsText, toast } from './core.js';

/* =====================================================================
   Naujos duomenų bazės kūrimas DI skydelyje. Vartotojas įveda bazės
   pavadinimą, tada čia nurodo lentelės pavadinimą, stulpelių ir eilučių
   skaičių, stulpelių pavadinimus ir (jei nori) pačias reikšmes.
   Prieš kuriant visada parodomas patvirtinimo langas.
   ===================================================================== */

export const MAX_COLUMNS = 12;
export const MAX_ROWS = 50;

const IDENT = /^[\p{L}_][\p{L}\p{N}_]{0,62}$/u;

const typeName = (type) => (TYPES.find(([value]) => value === type) || [type, type])[1].toLowerCase();

function clampInt(value, min, max) {
  const n = Number.parseInt(value, 10);
  if (!Number.isFinite(n)) return null;
  return Math.min(max, Math.max(min, n));
}

/**
 * @param {{ name: string, onCancel: () => void, onCreated: (name: string) => void }} options
 * @returns {HTMLElement} kortelė su forma; elementas turi metodą focusFirst()
 */
export function buildCreateWizard({ name, onCancel, onCreated }) {
  const st = {
    table: 'duomenys',
    cols: [{ name: '', type: 'TEXT' }, { name: '', type: 'TEXT' }, { name: '', type: 'TEXT' }],
    grid: Array.from({ length: 5 }, () => ['', '', '']),
  };

  let headerLabels = [];

  // ---------- Pagrindiniai laukai ----------

  const tableInput = h('input', {
    type: 'text', maxlength: '63', autocomplete: 'off', value: st.table, 'aria-label': 'Lentelės pavadinimas',
    oninput: (e) => { st.table = e.target.value; },
  });

  const colCountInput = h('input', {
    type: 'number', min: '1', max: String(MAX_COLUMNS), step: '1', value: String(st.cols.length),
    inputmode: 'numeric', 'aria-label': 'Stulpelių skaičius',
    oninput: (e) => {
      const n = clampInt(e.target.value, 1, MAX_COLUMNS);
      if (n !== null && String(n) === e.target.value.trim()) setColumnCount(n);
    },
    onchange: (e) => {
      const n = clampInt(e.target.value, 1, MAX_COLUMNS) ?? st.cols.length;
      e.target.value = String(n);
      setColumnCount(n);
    },
  });

  const rowCountInput = h('input', {
    type: 'number', min: '0', max: String(MAX_ROWS), step: '1', value: String(st.grid.length),
    inputmode: 'numeric', 'aria-label': 'Eilučių skaičius',
    oninput: (e) => {
      const n = clampInt(e.target.value, 0, MAX_ROWS);
      if (n !== null && String(n) === e.target.value.trim()) setRowCount(n);
    },
    onchange: (e) => {
      const n = clampInt(e.target.value, 0, MAX_ROWS) ?? st.grid.length;
      e.target.value = String(n);
      setRowCount(n);
    },
  });

  const colsBox = h('div', { class: 'wiz-cols' });
  const gridBox = h('div', { class: 'wiz-grid' });
  const errorEl = h('p', { class: 'notice error', role: 'alert', hidden: true });

  // ---------- Būsenos keitimas ----------

  function setColumnCount(n) {
    if (n === st.cols.length) return;
    while (st.cols.length < n) st.cols.push({ name: '', type: 'TEXT' });
    st.cols.length = n;
    for (const row of st.grid) {
      while (row.length < n) row.push('');
      row.length = n;
    }
    paintColumns();
    paintGrid();
  }

  function setRowCount(n) {
    if (n === st.grid.length) return;
    while (st.grid.length < n) st.grid.push(st.cols.map(() => ''));
    st.grid.length = n;
    paintGrid();
  }

  // ---------- Piešimas ----------

  function paintColumns() {
    colsBox.replaceChildren(...st.cols.map((col, i) => {
      const nameInput = h('input', {
        type: 'text', maxlength: '63', autocomplete: 'off', value: col.name,
        placeholder: i === 0 ? 'pvz., vardas' : (i === 1 ? 'pvz., miestas' : 'stulpelio pavadinimas'),
        'aria-label': `${i + 1}-o stulpelio pavadinimas`,
        oninput: (e) => {
          col.name = e.target.value;
          if (headerLabels[i]) headerLabels[i].textContent = col.name.trim() || `stulpelis ${i + 1}`;
        },
      });

      const type = typeSelect(col.type);
      type.setAttribute('aria-label', `${i + 1}-o stulpelio tipas`);
      type.addEventListener('change', () => {
        col.type = type.value;
        for (const row of st.grid) {
          // Senos reikšmės gali netikti naujam tipui (pvz., tekstas „taip / ne“ laukelyje).
          if (col.type === 'BOOLEAN' && !['taip', 'ne'].includes(row[i])) row[i] = '';
          if (col.type === 'DATE' && !/^\d{4}-\d{2}-\d{2}$/.test(row[i])) row[i] = '';
        }
        paintGrid();
      });

      return h('div', { class: 'wiz-col' }, h('span', { class: 'wiz-no', 'aria-hidden': 'true' }, String(i + 1)), nameInput, type);
    }));
  }

  function cellInput(r, c) {
    const col = st.cols[c];
    const label = `${r + 1}. eilutė, ${col.name.trim() || `stulpelis ${c + 1}`}`;
    const value = st.grid[r][c];
    let el;

    if (col.type === 'BOOLEAN') {
      el = h('select', { 'aria-label': label },
        h('option', { value: '' }, 'nenurodyta'),
        h('option', { value: 'taip' }, 'taip'),
        h('option', { value: 'ne' }, 'ne'));
      el.value = value;
      el.addEventListener('change', () => { st.grid[r][c] = el.value; });
    } else if (col.type === 'DATE') {
      el = h('input', { type: 'date', 'aria-label': label });
      el.value = value;
      el.addEventListener('input', () => { st.grid[r][c] = el.value; });
    } else {
      el = h('input', {
        type: 'text', autocomplete: 'off', 'aria-label': label,
        inputmode: col.type === 'INTEGER' ? 'numeric' : (col.type === 'REAL' ? 'decimal' : 'text'),
      });
      el.value = value;
      el.addEventListener('input', () => { st.grid[r][c] = el.value; });
    }

    return el;
  }

  function paintGrid() {
    if (st.grid.length === 0) {
      headerLabels = [];
      gridBox.replaceChildren(h('p', { class: 'hint' },
        'Eilučių nebus: bazė bus sukurta su tuščia lentele, o įrašus pridėsite vėliau.'));
      return;
    }

    headerLabels = st.cols.map((col, i) => h('span', {}, col.name.trim() || `stulpelis ${i + 1}`));

    const head = h('thead', {}, h('tr', {},
      h('th', { scope: 'col', class: 'wiz-no' }, '#'),
      ...st.cols.map((col, i) => h('th', { scope: 'col' }, headerLabels[i],
        h('span', { class: 'col-type-hint' }, typeName(col.type))))));

    const body = h('tbody', {}, ...st.grid.map((row, r) =>
      h('tr', {},
        h('td', { class: 'wiz-no' }, String(r + 1)),
        ...row.map((_, c) => h('td', {}, cellInput(r, c))))));

    gridBox.replaceChildren(
      h('div', { class: 'table-wrap', tabindex: '0', role: 'region', 'aria-label': 'Pradiniai duomenys' },
        h('table', { class: 'grid editable wiz-table' }, head, body)));
  }

  // ---------- Patikra ir kūrimas ----------

  function fail(message) {
    errorEl.textContent = message;
    errorEl.hidden = false;
    errorEl.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    return null;
  }

  /** Surenka formos duomenis arba parodo pirmą rastą klaidą. */
  function collect() {
    errorEl.hidden = true;

    const table = st.table.trim() || 'duomenys';
    if (!IDENT.test(table)) {
      return fail('Lentelės pavadinime leidžiamos raidės, skaičiai ir pabraukimas; jis negali prasidėti skaičiumi.');
    }

    const seen = new Set(['id']);
    const columns = [];
    for (let i = 0; i < st.cols.length; i++) {
      const columnName = st.cols[i].name.trim();
      if (!columnName) return fail(`Įrašykite ${i + 1}-o stulpelio pavadinimą.`);
      if (!IDENT.test(columnName)) {
        return fail(`Stulpelio „${columnName}“ pavadinime leidžiamos raidės, skaičiai ir pabraukimas; jis negali prasidėti skaičiumi.`);
      }
      if (seen.has(columnName.toLowerCase())) {
        return fail(`Stulpelio pavadinimas „${columnName}“ kartojasi arba yra rezervuotas („id“ sukuriamas automatiškai).`);
      }
      seen.add(columnName.toLowerCase());
      columns.push({ name: columnName, type: st.cols[i].type });
    }

    const values = st.grid.map((row) => row.map((value) => (value.trim() === '' ? null : value.trim())));
    return { name, tableName: table, rows: st.grid.length, columns, values };
  }

  async function review() {
    const spec = collect();
    if (!spec) return;

    const filledRows = spec.values.filter((row) => row.some((value) => value !== null)).length;

    const ok = await openDialog({
      title: 'Sukurti šią duomenų bazę?',
      okLabel: 'Taip, sukurti',
      body: [
        h('p', {}, `Bus sukurta duomenų bazė „${spec.name}“ su lentele „${spec.tableName}“.`),
        h('ul', { class: 'wiz-summary' },
          ...spec.columns.map((col) => h('li', {}, h('strong', {}, col.name), ` – ${typeName(col.type)}`))),
        h('p', {}, spec.rows === 0
          ? 'Lentelė bus tuščia.'
          : `Lentelėje bus ${recordsText(spec.rows)}, iš jų su duomenimis: ${filledRows}.`),
        h('p', { class: 'hint' }, 'Stulpelis „id“ sukuriamas automatiškai. Struktūrą ir duomenis vėliau galėsite keisti.'),
      ],
      onSubmit: () => api('POST', '/api/databases/build', spec),
    });
    if (!ok) return;

    toast(`Duomenų bazė „${spec.name}“ sukurta.`);
    onCreated(spec.name);
  }

  // ---------- Kortelė ----------

  paintColumns();
  paintGrid();

  const el = h('form', {
    class: 'wizard',
    novalidate: true,
    onsubmit: (e) => { e.preventDefault(); review(); },
  },
  h('header', { class: 'wizard-head' },
    h('h3', {}, `Nauja duomenų bazė „${name}“`),
    h('p', { class: 'hint' }, 'Nurodykite, kiek stulpelių ir eilučių turi būti, ir kaip jie vadinasi. Reikšmes galite palikti tuščias.')),
  h('div', { class: 'wiz-basics' },
    h('label', { class: 'field' }, h('span', { class: 'field-label' }, 'Lentelės pavadinimas'), tableInput),
    h('label', { class: 'field' }, h('span', { class: 'field-label' }, `Stulpelių (iki ${MAX_COLUMNS})`), colCountInput),
    h('label', { class: 'field' }, h('span', { class: 'field-label' }, `Eilučių (iki ${MAX_ROWS})`), rowCountInput)),
  h('div', { class: 'wiz-section' },
    h('h4', {}, 'Stulpeliai'),
    colsBox),
  h('div', { class: 'wiz-section' },
    h('h4', {}, 'Eilutės'),
    gridBox),
  errorEl,
  h('div', { class: 'wiz-actions' },
    h('button', { type: 'button', class: 'btn ghost', onclick: onCancel }, 'Atšaukti'),
    h('button', { type: 'submit', class: 'btn primary' }, 'Peržiūrėti ir sukurti')));

  el.focusFirst = () => {
    const first = colsBox.querySelector('input');
    if (first) first.focus();
  };

  return el;
}
