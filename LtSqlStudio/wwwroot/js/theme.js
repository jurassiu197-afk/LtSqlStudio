// Įkeliamas sinchroniškai prieš puslapio piešimą, kad tema nesumirgėtų.
(function () {
  var theme = 'dark';
  try {
    var saved = localStorage.getItem('ltsql.theme');
    if (saved === 'light' || saved === 'dark') theme = saved;
    else if (window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches) theme = 'light';
  } catch (e) { /* privatus langas */ }
  document.documentElement.dataset.theme = theme;
})();
