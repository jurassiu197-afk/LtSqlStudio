'use strict';

import { h, api, link } from './core.js';

/* =====================================================================
   Naudojimo instrukcija: kaip valdyti sistemą komandomis ir balsu.
   Komandų sąrašas imamas iš serverio (tas pats, kurį rodo komanda „pagalba“).
   ===================================================================== */

export async function mountHelp(view) {
  view.classList.add('help-page');
  view.replaceChildren(h('p', { class: 'loading-line' }, 'Kraunama…'));

  let groups = [];
  try {
    groups = await api('GET', '/api/help');
  } catch { /* instrukcija veikia ir be sąrašo */ }

  const example = (text) => h('li', {}, h('code', {}, text));

  view.replaceChildren(
    h('header', { class: 'ask-copy' },
      h('h1', {}, 'Kaip naudotis'),
      h('p', { class: 'lead' }, 'Sistemą valdote paprastomis lietuviškomis komandomis: rašote jas arba sakote balsu. SQL mokėti nereikia.')),

    h('div', { class: 'manual' },
      h('section', {},
        h('h2', {}, '1. Pradžia'),
        h('ol', {},
          h('li', {}, 'Prisijunkite arba užsiregistruokite.'),
          h('li', {}, 'Pradžios puslapyje paspauskite „Pridėti pavyzdinę“ arba pasirinkite sistemos šabloną (pvz., „Biblioteka“). Galite ir parašyti: „sukurk sandėlio sistemą“.'),
          h('li', {}, 'Atidarykite sukurtą duomenų bazę. Viršuje rasite komandų juostą, žemiau – lenteles su duomenimis.'))),

      h('section', {},
        h('h2', {}, '2. Komandos'),
        h('p', {}, 'Komandą įrašykite į juostą ir spauskite „Vykdyti“. Atpažinimas vyksta dirbtinio intelekto modeliu, o veiksmą atlieka pati programa. Pavyzdžiai:'),
        h('ul', {},
          example('sukurk naują įrašą'),
          example('išfiltruok rugsėjo mėn. įrašus'),
          example('rodyk klientus iš Kauno'),
          example('surikiuok pagal kainą nuo didžiausios'),
          example('ataskaita: užsakymų suma pagal mėnesį'),
          example('ištrink visus neapmokėtus užsakymus')),
        h('p', { class: 'hint' }, 'Rodyklė aukštyn lauke grąžina ankstesnę komandą. Filtrus ir rikiavimą galima nuimti ir paspaudus „×“ prie jų.')),

      h('section', {},
        h('h2', {}, '3. Balso valdymas'),
        h('ol', {},
          h('li', {}, 'Paspauskite mikrofono mygtuką kairėje nuo komandų juostos ir leiskite naršyklei naudoti mikrofoną.'),
          h('li', {}, 'Aiškiai pasakykite komandą lietuviškai. Tekstas atsiras lauke.'),
          h('li', {}, 'Jei pažymėta „vykdyti iškart“, komanda įvykdoma pati; kitaip paspauskite „Vykdyti“.')),
        h('p', { class: 'hint' }, 'Veikia Chrome, Edge ir Safari. Garsą atpažįsta naršyklės paslauga, todėl reikia interneto. Firefox balso atpažinimo neturi, bet komandas galima rašyti.')),

      h('section', {},
        h('h2', {}, '4. Formos, keitimas ir trynimas'),
        h('ul', {},
          h('li', {}, '„Sukurk naują įrašą“ atidaro formą. Jei komandoje paminėjote reikšmes, jos jau įrašytos, o laukai pažymėti. Įrašas išsaugomas tik paspaudus „Išsaugoti“.'),
          h('li', {}, 'Jei komanda keičia vieną įrašą, atsidaro to įrašo redagavimo forma su pakeitimais.'),
          h('li', {}, 'Jei keičiami keli įrašai arba kažkas trinama, pirmiausia parodoma kortelė su įrašų skaičiumi ir peržiūra. Duomenys pasikeičia tik paspaudus „Patvirtinti“.'))),

      h('section', {},
        h('h2', {}, '5. Ataskaitos'),
        h('p', {}, 'Komandos, kuriose sakote „ataskaita“, „pagal mėnesį“, „diagrama“, parodo santrauką. Diagramos rūšį galima keisti (stulpelinė, linija, skritulinė, lentelė). Mygtukais galima atsisiųsti CSV arba spausdinti; naršyklės spausdinimo lange pasirinkite „Išsaugoti kaip PDF“.')),

      h('section', {},
        h('h2', {}, '6. Kokias sistemas galima sukurti'),
        h('p', {}, 'Paruošti šablonai: klientai ir užsakymai, biblioteka, sandėlis, personalas, projektai ir užduotys, mokykla. Taip pat galite aprašyti savo sistemą, pvz., „sukurk sistemą šunų prieglaudai“: programa pasiūlys lenteles ir stulpelius, o jūs patvirtinsite.')),

      h('section', {},
        h('h2', {}, '7. Sudėtingi klausimai'),
        h('p', {}, 'Jei komandų neužtenka (pvz., reikia kelių lentelių), klauskite lietuviškai. Skirtuke „Klausimai“ programa paruošia tik skaitančią užklausą; ją galima peržiūrėti ir pataisyti.')),

      groups.length > 0
        ? h('section', {},
          h('h2', {}, 'Visos komandų grupės'),
          ...groups.map((g) => h('div', {},
            h('h3', {}, g.title),
            h('p', {}, g.description),
            h('ul', {}, ...g.examples.map(example)))))
        : null,

      h('section', {},
        h('h2', {}, 'Dažnos problemos'),
        h('ul', {},
          h('li', {}, 'Komanda nesuprasta: nurodykite lentelę ar stulpelį, pvz., „klientai iš Kauno“.'),
          h('li', {}, 'Mikrofonas neveikia: patikrinkite leidimą adreso juostoje ir naršyklę (Chrome, Edge ar Safari).'),
          h('li', {}, 'Rodoma „per daug užklausų“: palaukite minutę; nemokamas modelis turi limitą.'))),

      h('div', { class: 'actions' }, h('a', { class: 'btn primary', href: link('/') }, 'Grįžti į pradžią'))));
}
