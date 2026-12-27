'use strict';

import {
  h, api, dbUrl, tableUrl, toast, run, openDialog, confirmAction, field, typeSelect,
  recordsText, typeLabel, isNumericType, formatCell,
} from './core.js';
import { icon } from './ui.js';
import { downloadCsvFile, printNode } from './report.js';

/* =====================================================================
   Lentelių redaktorius: lentelių sąrašas, stulpeliai, eilučių peržiūra,
   keitimas, pridėjimas ir trynimas.
   ===================================================================== */

/**
 * @param {HTMLElement} container
 * @param {{ db: string, schema: object, initialTable?: string, onSchemaChange: (schema: object) => void }} options
 */
export function mountTables(container, { db, schema: initialSchema, initialTable, onSchemaChange }) {
  let schema = initialSchema;
  const st = {
    table: initialTable || null,
    page: 1,
    pageSize: 50,
    rows: null,
    loading: false,
    editingId: null,
    structureOpen: false,
    filter: null,   // { match: 'all' | 'any', items: [{ column, op, value, value2 }] }
    sort: null,     // { column, direction: 'asc' | 'desc' }
    limit: null,    // „rodyti tik pirmus N“
  };

  // ---------- Duomenų gavimas ----------

  /** Užklausos adreso dalis su filtru, rikiavimu ir riba (serveris juos tikrina pagal schemą). */
  function viewQuery() {
    const parts = [];
    if (st.filter && st.filter.items.length > 0) parts.push(`filter=${encodeURIComponent(JSON.stringify(st.filter))}`);
    if (st.sort) parts.push(`sort=${encodeURIComponent(st.sort.column)}&dir=${st.sort.direction}`);
    if (st.limit) parts.push(`limit=${st.limit}`);
    return parts.length > 0 ? `&${parts.join('&')}` : '';
  }

  async function fetchRows(table, page, pageSize = st.pageSize) {
    const base = `${tableUrl(db, table)}/rows?pageSize=${pageSize}${viewQuery()}`;
    let data = await api('GET', `${base}&page=${page}`);
    if (data.rows.length === 0 && data.total > 0 && page > 1) {
      data = await api('GET', `${base}&page=${Math.ceil(data.total / data.pageSize)}`);
    }
    return data;
  }

  function loadRows() {
    if (st.loading) return st.loading;
    const { table, page } = st;
    st.loading = (async () => {
      try {
        const data = await fetchRows(table, page);
        if (st.table === table) {
          st.rows = data;
          st.page = data.page;
        }
      } catch (e) {
        toast(e.message, 'error');
        if (st.table === table) st.rows = { columns: [], rows: [], total: 0, page: 1, pageSize: st.pageSize };
      } finally {
        st.loading = null;
      }
      render();
    })();
    return st.loading;
  }

  /** Perkrauna schemą ir esamo puslapio eilutes, tada perpiešia vaizdą. */
  async function refreshTableView() {
    schema = await api('GET', `${dbUrl(db)}/schema`);
    onSchemaChange(schema);

    const exists = st.table && schema.tables.some((t) => t.name === st.table);
    st.rows = exists ? await fetchRows(st.table, st.page) : null;
    if (st.rows) st.page = st.rows.page;
    render();
  }

  const selectTable = (name) => {
    st.table = name;
    st.filter = null;
    st.sort = null;
    st.limit = null;
    st.page = 1;
    st.rows = null;
    st.editingId = null;
    render();
  };

  // ---------- Piešimas ----------

  function render() {
    const tables = schema.tables;

    if (tables.length === 0) {
      container.replaceChildren(h('div', { class: 'empty' },
        h('div', { class: 'empty-art', 'aria-hidden': 'true' }, icon('table', 40)),
        h('h2', {}, 'Šioje duomenų bazėje dar nėra lentelių'),
        h('p', {}, 'Lentelėje laikomi jūsų duomenys, pavyzdžiui, klientai su vardu, miestu ir registracijos data.'),
        h('div', { class: 'actions' }, newTableButton('primary'))));
      return;
    }

    const info = tables.find((t) => t.name === st.table) || tables[0];
    if (info.name !== st.table) {
      st.table = info.name;
      st.page = 1;
      st.rows = null;
      st.editingId = null;
    }
    if (!st.rows) loadRows();

    container.replaceChildren(h('div', { class: 'tables-layout' }, tableList(tables), tableDetail(info)));
  }

  const newTableButton = (kind) =>
    h('button', { type: 'button', class: `btn ${kind}`, onclick: createTable }, icon('plus', 16), 'Nauja lentelė');

  function tableList(tables) {
    return h('nav', { class: 'table-nav', 'aria-label': 'Lentelės' },
      h('div', { class: 'table-list' }, ...tables.map((t) =>
        h('button', {
          type: 'button', class: 'table-item', 'aria-current': String(t.name === st.table),
          onclick: () => selectTable(t.name),
        }, h('span', { class: 'table-name' }, t.name), h('span', { class: 'count' }, String(t.rowCount))))),
      h('div', { class: 'table-list-actions' }, newTableButton('ghost')));
  }

  function tableDetail(info) {
    return h('div', { class: 'table-detail' },
      h('div', { class: 'table-head' },
        h('h2', {}, info.name),
        h('div', { class: 'actions' },
          h('button', { type: 'button', class: 'btn ghost sm', onclick: () => renameTable(info) }, 'Pervadinti lentelę'),
          h('button', { type: 'button', class: 'btn quiet-danger sm', onclick: () => dropTable(info) }, 'Ištrinti lentelę'))),
      structure(info),
      viewBar(info),
      st.rows ? grid(info) : h('p', { class: 'loading-line' }, 'Kraunama…'));
  }

  // ---------- Stulpeliai ----------

  function structure(info) {
    const rows = info.columns.map((column) =>
      h('div', { class: 'col-row' },
        h('span', { class: 'col-name' }, column.name),
        h('span', { class: 'col-type' }, typeLabel(column)),
        h('span', { class: 'spacer' }),
        column.isPrimaryKey
          ? h('span', { class: 'hint' }, 'sukuriamas automatiškai')
          : [
            h('button', { type: 'button', class: 'btn ghost sm', onclick: () => renameColumn(info, column) }, 'Pervadinti'),
            h('button', { type: 'button', class: 'btn quiet-danger sm', onclick: () => dropColumn(info, column) }, 'Ištrinti'),
          ]));

    return h('details', {
      class: 'structure',
      open: st.structureOpen,
      ontoggle: (e) => { st.structureOpen = e.target.open; },
    },
    h('summary', {}, `Stulpeliai (${info.columns.length})`),
    h('div', { class: 'structure-body' }, ...rows, addColumnForm(info)));
  }

  function addColumnForm(info) {
    const name = h('input', {
      type: 'text', maxlength: '63', autocomplete: 'off',
      placeholder: 'Naujo stulpelio pavadinimas', 'aria-label': 'Naujo stulpelio pavadinimas',
    });
    const type = typeSelect('TEXT');

    return h('form', {
      class: 'add-col',
      onsubmit: (e) => {
        e.preventDefault();
        run(async () => {
          await api('POST', `${tableUrl(db, info.name)}/columns`, { name: name.value.trim(), type: type.value });
          toast('Stulpelis pridėtas.');
          await refreshTableView();
        });
      },
    }, name, type, h('button', { type: 'submit', class: 'btn ghost sm' }, 'Pridėti stulpelį'));
  }

  async function renameColumn(info, column) {
    const input = h('input', { type: 'text', maxlength: '63', autocomplete: 'off', value: column.name });
    const ok = await openDialog({
      title: 'Pervadinti stulpelį',
      okLabel: 'Pervadinti',
      body: field('Naujas pavadinimas', input),
      onSubmit: () => api('PUT', `${tableUrl(db, info.name)}/columns/${encodeURIComponent(column.name)}`,
        { newName: input.value.trim() }),
    });
    if (ok) {
      toast('Stulpelis pervadintas.');
      await run(refreshTableView);
    }
  }

  async function dropColumn(info, column) {
    const ok = await confirmAction({
      title: 'Ištrinti stulpelį',
      message: `Ištrinti stulpelį „${column.name}“ ir visas jo reikšmes? Šio veiksmo atšaukti negalima.`,
      okLabel: 'Ištrinti',
      onConfirm: () => api('DELETE', `${tableUrl(db, info.name)}/columns/${encodeURIComponent(column.name)}`),
    });
    if (ok) {
      toast('Stulpelis ištrintas.');
      await run(refreshTableView);
    }
  }

  // ---------- Lentelių kūrimas, pervadinimas, trynimas ----------

  async function createTable() {
    const nameInput = h('input', { type: 'text', maxlength: '63', autocomplete: 'off', placeholder: 'pvz., klientai' });
    const columnsBox = h('div', { class: 'new-cols' });

    const addColumn = () => {
      const name = h('input', {
        type: 'text', maxlength: '63', autocomplete: 'off',
        placeholder: 'Stulpelio pavadinimas', 'aria-label': 'Stulpelio pavadinimas',
      });
      const type = typeSelect('TEXT');
      const row = h('div', { class: 'new-col' }, name, type,
        h('button', {
          type: 'button', class: 'btn quiet-danger sm',
          onclick: () => { if (columnsBox.children.length > 1) row.remove(); },
        }, 'Pašalinti'));
      row.readValue = () => ({ name: name.value.trim(), type: type.value });
      columnsBox.append(row);
      return name;
    };
    addColumn();

    const ok = await openDialog({
      title: 'Nauja lentelė',
      okLabel: 'Sukurti lentelę',
      body: [
        field('Lentelės pavadinimas', nameInput),
        h('div', { class: 'field' },
          h('span', { class: 'field-label' }, 'Stulpeliai'),
          columnsBox,
          h('div', {}, h('button', {
            type: 'button', class: 'btn ghost sm', onclick: () => addColumn().focus(),
          }, 'Pridėti stulpelį'))),
        h('p', { class: 'hint' }, 'Stulpelis „id“ sukuriamas automatiškai.'),
      ],
      onSubmit: () => api('POST', `${dbUrl(db)}/tables`, {
        name: nameInput.value.trim(),
        columns: [...columnsBox.children].map((row) => row.readValue()),
      }),
    });
    if (!ok) return;

    toast(`Lentelė „${nameInput.value.trim()}“ sukurta. Dabar galite pridėti eilučių.`);
    st.table = nameInput.value.trim();
    st.page = 1;
    st.rows = null;
    await run(refreshTableView);
  }

  async function renameTable(info) {
    const input = h('input', { type: 'text', maxlength: '63', autocomplete: 'off', value: info.name });
    const ok = await openDialog({
      title: 'Pervadinti lentelę',
      okLabel: 'Pervadinti',
      body: field('Naujas pavadinimas', input),
      onSubmit: () => api('PUT', tableUrl(db, info.name), { newName: input.value.trim() }),
    });
    if (!ok) return;

    toast('Lentelė pervadinta.');
    st.table = input.value.trim();
    await run(refreshTableView);
  }

  async function dropTable(info) {
    const ok = await confirmAction({
      title: 'Ištrinti lentelę',
      message: `Ištrinti lentelę „${info.name}“ ir visus jos įrašus (${info.rowCount})? Šio veiksmo atšaukti negalima.`,
      okLabel: 'Ištrinti',
      onConfirm: () => api('DELETE', tableUrl(db, info.name)),
    });
    if (!ok) return;

    toast('Lentelė ištrinta.');
    st.table = null;
    st.rows = null;
    st.page = 1;
    await run(refreshTableView);
  }

  // ---------- Vaizdas: filtras, rikiavimas, riba ----------

  const MONTHS = ['sausio', 'vasario', 'kovo', 'balandžio', 'gegužės', 'birželio', 'liepos', 'rugpjūčio', 'rugsėjo', 'spalio', 'lapkričio', 'gruodžio'];

  /** Filtro sąlyga žmogaus kalba (tas pats formatas kaip serverio atsakyme). */
  function describeItem(item) {
    const v = item.value ?? '';
    switch (item.op) {
      case 'eq': return `${item.column} = „${v}“`;
      case 'ne': return `${item.column} ≠ „${v}“`;
      case 'gt': return `${item.column} > ${v}`;
      case 'gte': return `${item.column} ≥ ${v}`;
      case 'lt': return `${item.column} < ${v}`;
      case 'lte': return `${item.column} ≤ ${v}`;
      case 'between': return `${item.column} nuo ${v} iki ${item.value2}`;
      case 'contains': return `${item.column} turi „${v}“`;
      case 'starts': return `${item.column} prasideda „${v}“`;
      case 'ends': return `${item.column} baigiasi „${v}“`;
      case 'month': return `${item.column}: ${MONTHS[Number(v) - 1] || v} mėn.`;
      case 'year': return `${item.column}: ${v} m.`;
      case 'empty': return `${item.column} tuščias`;
      case 'not_empty': return `${item.column} užpildytas`;
      default: return item.column;
    }
  }

  async function changeView(patch) {
    Object.assign(st, patch);
    st.page = 1;
    st.rows = null;
    st.editingId = null;
    render();
    await loadRows();
  }

  function removeFilterItem(index) {
    const items = st.filter.items.filter((_, i) => i !== index);
    return changeView({ filter: items.length > 0 ? { ...st.filter, items } : null });
  }

  function viewBar(info) {
    const chips = [];
    const joiner = st.filter && st.filter.match === 'any' ? 'arba' : 'ir';

    if (st.filter) {
      st.filter.items.forEach((item, i) => {
        if (i > 0) chips.push(h('span', { class: 'chip-join' }, joiner));
        chips.push(h('span', { class: 'view-chip filter' },
          icon('filter', 13), describeItem(item),
          h('button', { type: 'button', 'aria-label': `Pašalinti sąlygą: ${describeItem(item)}`, onclick: () => removeFilterItem(i) }, icon('x', 12))));
      });
    }

    if (st.sort) {
      chips.push(h('span', { class: 'view-chip sort' },
        icon('sort', 13), `${st.sort.column} ${st.sort.direction === 'desc' ? '↓' : '↑'}`,
        h('button', { type: 'button', 'aria-label': 'Pašalinti rikiavimą', onclick: () => changeView({ sort: null }) }, icon('x', 12))));
    }

    if (st.limit) {
      chips.push(h('span', { class: 'view-chip limit' },
        `pirmi ${st.limit}`,
        h('button', { type: 'button', 'aria-label': 'Pašalinti ribą', onclick: () => changeView({ limit: null }) }, icon('x', 12))));
    }

    const active = Boolean(st.filter || st.sort || st.limit);

    return h('div', { class: 'view-bar' },
      h('div', { class: 'view-chips', 'aria-label': 'Taikomas vaizdas' },
        active ? chips : h('span', { class: 'hint' }, 'Rodomi visi įrašai. Filtrą ar rikiavimą galite nurodyti komandų juostoje.'),
        active ? h('button', {
          type: 'button', class: 'btn quiet sm', onclick: () => changeView({ filter: null, sort: null, limit: null }),
        }, 'Išvalyti') : null),
      h('div', { class: 'view-actions' },
        h('button', { type: 'button', class: 'btn primary sm', onclick: () => openRecordForm(info) }, icon('plus', 15), 'Naujas įrašas'),
        h('button', { type: 'button', class: 'btn quiet sm', onclick: () => exportView('csv') }, 'CSV'),
        h('button', { type: 'button', class: 'btn quiet sm', onclick: () => exportView('print') }, 'Spausdinti')));
  }

  /** Parsisiunčia visą rodomą vaizdą (iki 5000 įrašų), ne tik dabartinį puslapį. */
  async function collectAll(info) {
    const columns = st.rows ? st.rows.columns : info.columns;
    const rows = [];
    let page = 1;
    for (;;) {
      const data = await fetchRows(info.name, page, 200);
      rows.push(...data.rows);
      if (rows.length >= data.total || data.rows.length === 0 || rows.length >= 5000) break;
      page += 1;
    }
    return { columns, rows };
  }

  async function exportView(kind) {
    const info = schema.tables.find((t) => t.name === st.table);
    if (!info) return;
    await run(async () => {
      const { columns, rows } = await collectAll(info);
      if (kind === 'csv') {
        downloadCsvFile(columns.map((c) => c.name), rows.map((row) => row.map((v, i) => (columns[i].type === 'BOOLEAN' && v !== null ? Number(v) === 1 || v === true ? 'taip' : 'ne' : v))), `${info.name}.csv`);
        toast(`Atsisiųsta: ${recordsText(rows.length)}.`);
        return;
      }
      const filterText = st.filter ? st.filter.items.map(describeItem).join(st.filter.match === 'any' ? ' arba ' : ' ir ') : 'visi įrašai';
      const table = h('table', { class: 'grid' },
        h('thead', {}, h('tr', {}, ...columns.map((c) => h('th', { scope: 'col' }, c.name)))),
        h('tbody', {}, ...rows.map((row) => h('tr', {}, ...row.map((v, i) => h('td', {}, formatCell(v, columns[i].type)))))));
      printNode(h('section', { class: 'report-card' },
        h('h3', {}, `Lentelė „${info.name}“`),
        h('p', { class: 'hint' }, `${recordsText(rows.length)}; ${filterText}.`),
        table));
    });
  }

  // ---------- Įrašo forma (naujas arba redaguojamas įrašas) ----------

  /**
   * Dialogas su visais lentelės laukais. prefill – reikšmės iš komandos (pažymimos, kad vartotojas jas patikrintų).
   * row – esamo įrašo reikšmės (redagavimas). Išsaugoma tik paspaudus „Išsaugoti“.
   */
  async function openRecordForm(info, { row = null, prefill = {} } = {}) {
    const columns = st.rows && st.table === info.name && st.rows.columns.length > 0 ? st.rows.columns : info.columns;
    const idIndex = columns.findIndex((c) => c.isPrimaryKey);
    const id = row && idIndex >= 0 ? row[idIndex] : null;
    const preKeys = new Set(Object.keys(prefill).map((k) => k.toLowerCase()));
    const inputs = [];

    const fields = columns.map((c, i) => {
      if (c.isPrimaryKey) return null;
      const pre = Object.entries(prefill).find(([k]) => k.toLowerCase() === c.name.toLowerCase());
      const value = pre ? pre[1] : (row ? row[i] : null);
      const input = makeInput(c, value, (e) => { if (e.key === 'Enter' && e.target.tagName !== 'SELECT') e.preventDefault(); });
      inputs[i] = input;
      const filled = preKeys.has(c.name.toLowerCase());
      return h('label', { class: 'field rec-field' + (filled ? ' from-command' : '') },
        h('span', { class: 'field-label' }, c.name, h('em', {}, typeLabel(c)),
          filled ? h('b', { class: 'from-cmd-tag' }, 'iš komandos') : null),
        input);
    });

    const ok = await openDialog({
      title: id === null ? `Naujas įrašas: ${info.name}` : `Redaguoti įrašą: ${info.name} (id ${id})`,
      okLabel: 'Išsaugoti',
      wide: true,
      body: [
        Object.keys(prefill).length > 0
          ? h('p', { class: 'hint' }, 'Pažymėtus laukus užpildė jūsų komanda. Patikrinkite juos ir spauskite „Išsaugoti“.')
          : null,
        h('div', { class: 'rec-form' }, ...fields),
      ],
      onSubmit: async () => {
        const values = {};
        columns.forEach((c, i) => { if (!c.isPrimaryKey) values[c.name] = readInput(inputs[i]); });
        if (id === null) await api('POST', `${tableUrl(db, info.name)}/rows`, { values });
        else await api('PUT', `${tableUrl(db, info.name)}/rows/${id}`, { values });
      },
    });
    if (!ok) return false;

    toast(id === null ? 'Įrašas pridėtas.' : 'Įrašas išsaugotas.');
    if (id === null && st.rows) {
      st.page = Math.max(1, Math.ceil((st.rows.total + 1) / st.rows.pageSize));
    }
    await run(refreshTableView);
    return true;
  }

  // ---------- Eilučių lentelė (peržiūra, keitimas, pridėjimas) ----------

  function makeInput(column, value, onKey) {
    const type = column.type.toUpperCase();
    const empty = value === null || value === undefined;
    let el;

    if (type === 'BOOLEAN') {
      el = h('select', { 'aria-label': column.name },
        h('option', { value: '' }, 'nenurodyta'),
        h('option', { value: '1' }, 'taip'),
        h('option', { value: '0' }, 'ne'));
      el.value = empty ? '' : (value === true || value === 1 || value === '1' || value === 'true' ? '1' : '0');
    } else if (type === 'DATE') {
      el = h('input', { type: 'date', 'aria-label': column.name });
      el.value = empty ? '' : String(value);
    } else {
      el = h('input', {
        type: 'text', 'aria-label': column.name, autocomplete: 'off',
        inputmode: type === 'INTEGER' ? 'numeric' : (type === 'REAL' ? 'decimal' : 'text'),
      });
      el.value = empty ? '' : (type === 'REAL' ? String(value).replace('.', ',') : String(value));
    }

    el.addEventListener('keydown', onKey);
    return el;
  }

  /** Tuščias laukas siunčiamas kaip null (NULL duomenų bazėje). */
  const readInput = (el) => (el.value.trim() === '' ? null : el.value);

  function grid(info) {
    const data = st.rows;
    const columns = data.columns.length > 0 ? data.columns : info.columns;
    const idIndex = columns.findIndex((c) => c.isPrimaryKey);

    const cycleSort = (column) => {
      const current = st.sort && st.sort.column === column.name ? st.sort.direction : null;
      const next = current === null ? 'asc' : current === 'asc' ? 'desc' : null;
      return changeView({ sort: next ? { column: column.name, direction: next } : null });
    };

    const head = h('thead', {}, h('tr', {},
      ...columns.map((c) => {
        const sorted = st.sort && st.sort.column === c.name ? st.sort.direction : null;
        return h('th', {
          class: (isNumericType(c.type) ? 'num ' : '') + 'sortable',
          scope: 'col',
          'aria-sort': sorted === 'asc' ? 'ascending' : sorted === 'desc' ? 'descending' : 'none',
        },
        h('button', { type: 'button', class: 'th-sort', title: 'Rikiuoti pagal šį stulpelį', onclick: () => cycleSort(c) },
          c.name, sorted ? h('span', { class: 'sort-arrow', 'aria-hidden': 'true' }, sorted === 'asc' ? '↑' : '↓') : null),
        h('span', { class: 'col-type-hint' }, typeLabel(c)));
      }),
      h('th', {}, h('span', { class: 'sr-only' }, 'Veiksmai'))));

    const emptyView = data.rows.length === 0 && (st.filter || st.limit)
      ? h('tr', {}, h('td', { colspan: String(columns.length + 1), class: 'empty-cell' }, 'Pagal šias sąlygas įrašų nerasta.'))
      : null;

    const body = h('tbody', {},
      emptyView,
      ...data.rows.map((row) => {
        const id = row[idIndex];
        return st.editingId === id ? editRow(info, columns, row, id) : viewRow(info, columns, row, id);
      }),
      newRow(info, columns));

    const pages = Math.max(1, Math.ceil(data.total / data.pageSize));
    const go = (page) => {
      st.page = page;
      st.rows = null;
      st.editingId = null;
      render();
    };

    const pager = h('div', { class: 'pager' },
      pages > 1 ? h('button', {
        type: 'button', class: 'btn ghost sm', disabled: data.page <= 1, onclick: () => go(data.page - 1),
      }, 'Ankstesnis') : null,
      h('span', { class: 'hint' },
        pages > 1 ? `Puslapis ${data.page} iš ${pages}. Iš viso ${recordsText(data.total)}.` : `Iš viso ${recordsText(data.total)}.`),
      pages > 1 ? h('button', {
        type: 'button', class: 'btn ghost sm', disabled: data.page >= pages, onclick: () => go(data.page + 1),
      }, 'Kitas') : null);

    return h('div', {},
      h('div', { class: 'table-wrap', tabindex: '0', role: 'region', 'aria-label': `Lentelės „${info.name}“ duomenys` },
        h('table', { class: 'grid editable' }, head, body)),
      pager);
  }

  function viewRow(info, columns, row, id) {
    return h('tr', {},
      ...columns.map((c, i) => h('td', {
        class: isNumericType(c.type) ? 'num' : (c.type.toUpperCase() === 'TEXT' ? 'text-cell' : ''),
      }, formatCell(row[i], c.type))),
      h('td', { class: 'row-actions' },
        h('button', {
          type: 'button', class: 'btn ghost sm',
          onclick: () => { st.editingId = id; render(); },
        }, 'Keisti'),
        h('button', { type: 'button', class: 'btn quiet-danger sm', onclick: () => deleteRow(info, id) }, 'Ištrinti')));
  }

  function editRow(info, columns, row, id) {
    const cancel = () => { st.editingId = null; render(); };
    const save = () => run(async () => {
      const values = {};
      columns.forEach((c, i) => { if (!c.isPrimaryKey) values[c.name] = readInput(inputs[i]); });
      await api('PUT', `${tableUrl(db, info.name)}/rows/${id}`, { values });
      st.editingId = null;
      toast('Eilutė išsaugota.');
      await refreshTableView();
    });
    const onKey = (e) => {
      if (e.key === 'Enter') { e.preventDefault(); save(); }
      else if (e.key === 'Escape') { e.preventDefault(); cancel(); }
    };

    const inputs = columns.map((c, i) => (c.isPrimaryKey ? null : makeInput(c, row[i], onKey)));

    const tr = h('tr', { class: 'editing' },
      ...columns.map((c, i) => h('td', { class: isNumericType(c.type) && c.isPrimaryKey ? 'num' : '' },
        c.isPrimaryKey ? String(row[i]) : inputs[i])),
      h('td', { class: 'row-actions' },
        h('button', { type: 'button', class: 'btn primary sm', onclick: save }, 'Išsaugoti'),
        h('button', { type: 'button', class: 'btn ghost sm', onclick: cancel }, 'Atšaukti')));

    requestAnimationFrame(() => {
      const first = inputs.find((el) => el);
      if (first) first.focus();
    });
    return tr;
  }

  function newRow(info, columns) {
    const add = () => run(async () => {
      const values = {};
      columns.forEach((c, i) => { if (!c.isPrimaryKey) values[c.name] = readInput(inputs[i]); });
      await api('POST', `${tableUrl(db, info.name)}/rows`, { values });
      toast('Eilutė pridėta.');
      // Po pridėjimo parodome paskutinį puslapį, kad nauja eilutė būtų matoma.
      st.page = Math.max(1, Math.ceil((st.rows.total + 1) / st.rows.pageSize));
      await refreshTableView();
    });
    const onKey = (e) => {
      if (e.key === 'Enter') { e.preventDefault(); add(); }
    };

    const inputs = columns.map((c) => (c.isPrimaryKey ? null : makeInput(c, null, onKey)));

    return h('tr', { class: 'new-row' },
      ...columns.map((c, i) => h('td', {},
        c.isPrimaryKey ? h('span', { class: 'auto-id' }, 'nauja') : inputs[i])),
      h('td', { class: 'row-actions' },
        h('button', { type: 'button', class: 'btn primary sm', onclick: add }, 'Pridėti')));
  }

  async function deleteRow(info, id) {
    const ok = await confirmAction({
      title: 'Ištrinti eilutę',
      message: `Ištrinti eilutę, kurios id yra ${id}? Šio veiksmo atšaukti negalima.`,
      okLabel: 'Ištrinti',
      onConfirm: () => api('DELETE', `${tableUrl(db, info.name)}/rows/${id}`),
    });
    if (!ok) return;

    toast('Eilutė ištrinta.');
    await run(refreshTableView);
  }

  // ---------- Valdymas iš komandų juostos ----------

  const tableInfo = (name) => schema.tables.find((t) => t.name.toLowerCase() === String(name).toLowerCase());

  /** Pagal pirminį raktą randa vieną eilutę (redagavimo formai, kurią atidaro komanda). */
  async function fetchRowById(info, id) {
    const key = info.columns.find((c) => c.isPrimaryKey);
    if (!key) return null;
    const filter = { match: 'all', items: [{ column: key.name, op: 'eq', value: String(id) }] };
    const data = await api('GET', `${tableUrl(db, info.name)}/rows?pageSize=1&filter=${encodeURIComponent(JSON.stringify(filter))}`);
    return data.rows[0] || null;
  }

  render();
  return {
    destroy() { container.replaceChildren(); },

    /** Dabar rodomas vaizdas: lentelė, filtras, rikiavimas ir riba (komandų juosta siunčia tai serveriui kaip kontekstą). */
    getView: () => ({ table: st.table, filter: st.filter, sort: st.sort, limit: st.limit }),

    /** Atidaro lentelę ir (neprivaloma) pritaiko filtrą, rikiavimą ir ribą. Neperduoti laukai išvalomi. */
    async showTable(name, { filter = null, sort = null, limit = null } = {}) {
      const info = tableInfo(name);
      if (!info) throw new Error(`Lentelė „${name}“ nerasta.`);
      if (st.table !== info.name) {
        st.table = info.name;
        st.rows = null;
      }
      Object.assign(st, { filter, sort, limit, page: 1, rows: null, editingId: null });
      render();
      await loadRows();
    },

    /** Pakeičia tik nurodytas vaizdo dalis (pvz., tik rikiavimą), filtrą palikdama. */
    async patchView(patch) {
      await changeView(patch);
    },

    async openNewForm(name, values = {}) {
      const info = tableInfo(name) || tableInfo(st.table);
      if (!info) return;
      if (st.table !== info.name) await this.showTable(info.name);
      await openRecordForm(info, { prefill: values });
    },

    async openEditForm(name, rowId, values = {}) {
      const info = tableInfo(name) || tableInfo(st.table);
      if (!info) return;
      const row = await fetchRowById(info, rowId);
      if (!row) throw new Error('Įrašas nerastas.');
      await openRecordForm(info, { row, prefill: values });
    },

    exportView,

    /** Perkrauna schemą ir rodomas eilutes (po komandos, kuri pakeitė duomenis). */
    async refresh() {
      await refreshTableView();
    },
  };
}

