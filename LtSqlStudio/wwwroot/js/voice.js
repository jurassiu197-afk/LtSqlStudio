'use strict';

/* =====================================================================
   Balso valdymas: naršyklės Web Speech API (SpeechRecognition).
   Kalba nustatyta lt-LT. Veikia Chrome, Edge ir Safari (adresas turi
   būti https arba localhost); Firefox šios funkcijos neturi.
   Pastaba: kai kuriose naršyklėse (pvz., Chrome) garsas siunčiamas naršyklės
   gamintojo atpažinimo paslaugai, todėl reikia interneto ryšio.
   ===================================================================== */

const Recognition = window.SpeechRecognition || window.webkitSpeechRecognition || null;

export const voiceSupported = Boolean(Recognition);

const ERRORS = {
  'not-allowed': 'Naršyklė neturi leidimo naudoti mikrofoną. Leiskite jį adreso juostoje ir bandykite dar kartą.',
  'service-not-allowed': 'Naršyklė neleidžia balso atpažinimo šiame puslapyje.',
  'no-speech': 'Nieko neišgirdau. Paspauskite mikrofoną ir pasakykite komandą dar kartą.',
  'audio-capture': 'Nerastas mikrofonas. Patikrinkite, ar jis prijungtas.',
  network: 'Balso atpažinimui reikia interneto ryšio.',
  'language-not-supported': 'Naršyklė nepalaiko lietuvių kalbos atpažinimo.',
};

/**
 * @param {{
 *   onInterim: (text: string) => void,   // dar nebaigtas tekstas (rodomas lauke)
 *   onFinal: (text: string) => void,     // galutinis tekstas
 *   onState: (listening: boolean) => void,
 *   onError: (message: string) => void,
 * }} handlers
 */
export function createVoice({ onInterim, onFinal, onState, onError }) {
  let recognition = null;
  let listening = false;
  let finished = false;

  function start() {
    if (!Recognition) {
      onError('Šioje naršyklėje balso valdymo nėra. Naudokite Chrome, Edge arba Safari.');
      return;
    }
    if (listening) return;

    recognition = new Recognition();
    recognition.lang = 'lt-LT';
    recognition.interimResults = true;
    recognition.continuous = false;
    recognition.maxAlternatives = 1;
    finished = false;

    recognition.onstart = () => { listening = true; onState(true); };

    recognition.onresult = (event) => {
      let interim = '';
      let final = '';
      for (let i = event.resultIndex; i < event.results.length; i++) {
        const result = event.results[i];
        if (result.isFinal) final += result[0].transcript;
        else interim += result[0].transcript;
      }
      if (final.trim()) {
        finished = true;
        onFinal(final.trim());
      } else if (interim.trim()) {
        onInterim(interim.trim());
      }
    };

    recognition.onerror = (event) => {
      if (event.error === 'aborted') return;
      onError(ERRORS[event.error] || `Balso atpažinimo klaida (${event.error}).`);
    };

    recognition.onend = () => {
      listening = false;
      onState(false);
      recognition = null;
      if (!finished) onInterim('');
    };

    try {
      recognition.start();
    } catch {
      listening = false;
      onState(false);
    }
  }

  function stop() {
    if (recognition) recognition.stop();
  }

  return {
    supported: voiceSupported,
    get listening() { return listening; },
    toggle() { if (listening) stop(); else start(); },
    start,
    stop,
  };
}
