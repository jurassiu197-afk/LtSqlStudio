'use strict';

import {
  h, api, dbUrl, toast, link, typedConfirm, tablesText, recordsText,
} from './core.js';
import { icon } from './ui.js';
import { createQueryPanel, historyList } from './query.js';
import { mountTables } from './tables.js';
import { suggestionsFor } from './home.js';
import { mountCommandBar, exampleCommands } from './commands.js';

/* =====================================================================
   Vienos duomenų bazės puslapis: du skirtukai – klausimai lietuviškai
   ir lentelių redaktorius. Abu lieka atidaryti, kol vartotojas pereina
   tarp jų, todėl atsakymas niekur nedingsta.
   ===================================================================== */

export async function mountWorkspace(view, { name, tab, navigate }) {
  view.classList.add('workspace');
  view.replaceChildren(h('p', { class: 'loading-line' }, 'Kraunama…'));

  let schema;
  try {
    schema = await api('GET', `${dbUrl(name)}/schema`);
  } catch (e) {
    if (e.status !== 404) throw e;
    view.replaceChildren(h('div', { class: 'empty' },
      h('div', { class: 'empty-art', 'aria-hidden': 'true' }, icon('layers', 40)),
      h('h2', {}, 'Tokios duomenų bazės nėra'),
      h('p', {}, `Bazės „${name}“ nerasta. Ji galėjo būti ištrinta arba priklauso kitam vartotojui.`),
      h('div', { class: 'actions' }, h('a', { class: 'btn primary', href: link('/') }, 'Grįžti į pradžią'))));
    return;
  }

  // Pagrindinis vaizdas – duomenys (lentelės), valdomi komandų juostoje; laisvi klausimai – atskirame skirtuke.
  let active = tab === 'ask' ? 'ask' : 'tables';

  // ---------- Antraštė ----------

  const meta = h('p', { class: 'ws-meta' });
  const paintMeta = () => {
    const rows = schema.tables.reduce((sum, t) => sum + t.rowCount, 0);
    meta.textContent = `${tablesText(schema.tables.length)}, ${recordsText(rows)}`;
  };
  paintMeta();

  async function deleteDatabase() {
    const deleted = await typedConfirm({
      title: 'Ištrinti duomenų bazę?',
      message: `Bazė „${name}“ su visomis lentelėmis ir įrašais bus ištrinta negrįžtamai.`,
      phrase: name,
      okLabel: 'Ištrinti bazę',
      onConfirm: () => api('DELETE', dbUrl(name)),
    });
    if (!deleted) return;
    toast(`Duomenų bazė „${name}“ ištrinta.`);
    navigate('/');
  }

  const tabButtons = {
    tables: h('button', { type: 'button', role: 'tab', id: 'tab-tables', 'aria-controls': 'pane-tables', onclick: () => show('tables') },
      icon('table', 16), 'Duomenys'),
    ask: h('button', { type: 'button', role: 'tab', id: 'tab-ask', 'aria-controls': 'pane-ask', onclick: () => show('ask') },
      icon('spark', 16), 'Klausimai'),
  };

  // ---------- Klausimų skirtukas ----------

  const historyBox = h('div', { class: 'history-box' });

  const panel = createQueryPanel({
    db: name,
    suggestions: suggestionsFor(schema),
    onAnswered: reloadHistory,
    onDataChanged: refreshAfterChange,
  });

  /** Po patvirtinto DI pakeitimo atnaujiname lentelių skaičius ir lentelių skirtuką. */
  async function refreshAfterChange() {
    try {
      schema = await api('GET', `${dbUrl(name)}/schema`);
    } catch {
      return; // schema atsinaujins perkrovus puslapį
    }
    paintMeta();
    panel.setSuggestions(suggestionsFor(schema));

    // Lentelių skirtukas perpiešiamas iš naujo, kai jis bus atidarytas, kad rodytų pakeistus duomenis.
    tablesMounted = false;
    tablesController = null;
    tablesPane.replaceChildren();
    if (active === 'tables') ensureTables();
  }

  function paintHistory(items) {
    historyBox.replaceChildren(historyList(items, {
      showDb: false,
      onPick: (item) => {
        show('ask');
        panel.runSaved(item);
        panel.el.scrollIntoView({ behavior: 'smooth', block: 'start' });
      },
    }));
  }

  async function reloadHistory() {
    try {
      paintHistory(await api('GET', `/api/history?db=${encodeURIComponent(name)}&limit=8`));
    } catch { /* istorija nėra svarbi – klaidos nerodome */ }
  }

  const askPane = h('section', { class: 'pane', id: 'pane-ask', role: 'tabpanel', 'aria-labelledby': 'tab-ask' },
    panel.el,
    h('div', { class: 'block' },
      h('header', { class: 'block-head' }, h('h2', {}, 'Neseniai klausta šioje bazėje')),
      historyBox));

  // ---------- Lentelių skirtukas (sukuriamas pirmą kartą parodžius) ----------

  const tablesPane = h('section', { class: 'pane', id: 'pane-tables', role: 'tabpanel', 'aria-labelledby': 'tab-tables', hidden: true });
  let tablesMounted = false;
  let tablesController = null;

  function ensureTables() {
    if (tablesMounted) return;
    tablesMounted = true;
    tablesController = mountTables(tablesPane, {
      db: name,
      schema,
      onSchemaChange: (next) => {
        schema = next;
        paintMeta();
        panel.setSuggestions(suggestionsFor(schema));
        commandBar.setExamples(exampleCommands(schema));
      },
    });
  }

  /** Komandų juostai: parodo skirtuką „Duomenys“ ir grąžina lentelių valdiklį. */
  async function getController(showTab = true) {
    if (showTab) show('tables');
    return tablesMounted ? tablesController : null;
  }

  /** Po komandos, kuri pakeitė duomenis: atnaujina antraštės skaičius, nekeisdami atidaryto vaizdo. */
  async function refreshMeta() {
    try {
      schema = await api('GET', `${dbUrl(name)}/schema`);
    } catch {
      return;
    }
    paintMeta();
    panel.setSuggestions(suggestionsFor(schema));
    commandBar.setExamples(exampleCommands(schema));
  }

  const commandBar = mountCommandBar({
    db: name,
    examples: exampleCommands(schema),
    getController,
    peekView: () => (tablesMounted && tablesController ? tablesController.getView() : null),
    onDataChanged: refreshMeta,
    onStructureChanged: refreshMeta,
  });

  // ---------- Skirtukų perjungimas ----------

  function show(next, { replaceUrl = true } = {}) {
    active = next;
    for (const [id, button] of Object.entries(tabButtons)) {
      const on = id === active;
      button.setAttribute('aria-selected', String(on));
      button.tabIndex = on ? 0 : -1;
    }
    askPane.hidden = active !== 'ask';
    tablesPane.hidden = active !== 'tables';
    if (active === 'tables') ensureTables();

    // Adresas atnaujinamas be naujos naršyklės istorijos įrašo ir be viso puslapio perpiešimo.
    if (replaceUrl) {
      const hash = link(`/db/${encodeURIComponent(name)}${active === 'ask' ? '/ask' : ''}`);
      history.replaceState(null, '', hash);
    }
  }

  const tabList = h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Duomenų bazės skiltys' },
    tabButtons.tables, tabButtons.ask);

  tabList.addEventListener('keydown', (e) => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    const next = active === 'tables' ? 'ask' : 'tables';
    show(next);
    tabButtons[next].focus();
  });

  view.replaceChildren(
    h('header', { class: 'ws-head' },
      h('a', { class: 'back', href: link('/') }, icon('back', 16), 'Visos bazės'),
      h('div', { class: 'ws-title' },
        h('div', {},
          h('h1', {}, name),
          meta),
        h('div', { class: 'actions' },
          h('button', { type: 'button', class: 'btn quiet-danger sm', onclick: deleteDatabase }, icon('trash', 16), 'Ištrinti bazę'))),
      tabList),
    commandBar.el,
    askPane,
    tablesPane);

  show(active, { replaceUrl: false });
  reloadHistory();
}
