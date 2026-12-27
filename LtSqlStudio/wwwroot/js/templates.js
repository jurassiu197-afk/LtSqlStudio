'use strict';

import { h, api, tablesText } from './core.js';
import { openSystemDialog } from './commands.js';

/* =====================================================================
   Informacinių sistemų šablonai: paruoštos kelių lentelių sistemos su
   pavyzdiniais duomenimis (klientai ir užsakymai, biblioteka, sandėlis ...).
   ===================================================================== */

/** Šablonų kortelės; paspaudus atidaromas patvirtinimo dialogas. */
export async function mountTemplateGallery() {
  const grid = h('div', { class: 'tpl-grid' }, h('p', { class: 'loading-line' }, 'Kraunama…'));

  try {
    const templates = await api('GET', '/api/templates');

    grid.replaceChildren(...templates.map((t) =>
      h('button', {
        type: 'button', class: 'tpl-card',
        onclick: () => openSystemDialog({
          title: t.title,
          description: t.description,
          name: t.defaultName,
          tables: t.tables.map((tb) => ({ name: tb.name, columns: tb.columns, rows: tb.rows })),
          submit: (name) => api('POST', '/api/databases/system', { name, template: t.key }),
        }),
      },
      h('h3', {}, t.title),
      h('p', {}, t.description),
      h('p', { class: 'tpl-tables' }, `${tablesText(t.tables.length)}: ${t.tables.map((tb) => tb.name).join(', ')}`))));
  } catch (e) {
    grid.replaceChildren(h('div', { class: 'notice error' }, e.message));
  }

  return grid;
}
