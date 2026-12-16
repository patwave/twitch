// SPDX-License-Identifier: GPL-2.0-or-later
// Panneau : les réglages sont gardés dans browser.storage.local (clé « soundGuard » : { on, mask, levels }, voir
// TREATMENTS dans engine.js), et chaque onglet les suit (content.js). L'état de l'onglet courant (gardé par
// background.js) est relu une fois par seconde.
(async () => {
  const LEVELS = ['Light', 'Medium', 'Strong', 'Drastic'];
  // préréglages : [cran des sauts, reprises, passages forts, aigus, sons purs, coups répétés, zone 2-5 kHz],
  // null = décoché. Ils ne font que
  // remplir les cases. Hyperacusis est aussi le réglage par défaut (DEFAULT_CONFIG dans engine.js) ; Migraine
  // attack est le mode drastique retenu à l'écoute (tout au plus fort).
  const PRESETS = {
    light: [0, null, null, null, null, null, null],
    hyperacusis: [1, null, 1, 1, null, null, 1],
    migraine: [2, null, 2, 2, null, null, 2],
    // le mode drastique écouté le 2026-12-16 : coups répétés et zone sensible pas encore entendus, laissés décochés
    'migraine-attack': [3, 3, 3, 3, 3, null, null],
    autism: [2, 1, 1, 3, 2, 2, 2],
    startle: [3, 2, 1, null, null, 2, null],
  };
  const DEFAULT_CONFIG = { on: true, ...fromPreset(PRESETS.hyperacusis) };

  const [tab] = await browser.tabs.query({ active: true, currentWindow: true });
  const on = document.getElementById('on');
  const rows = [...document.querySelectorAll('#treatments .treatment')];
  const learning = document.getElementById('learning');
  const restart = document.getElementById('restart');
  const statusBox = document.getElementById('status');
  const copied = document.getElementById('copied');

  function fromPreset(levels) {
    let mask = 0, bits = 0;
    levels.forEach((level, i) => {
      if (level === null) return;
      mask |= 1 << i;
      bits |= level << (2 * i);
    });
    return { mask, levels: bits };
  }

  for (const row of rows) {
    const select = row.querySelector('select');
    LEVELS.forEach((name, i) => select.append(new Option(name, String(i))));
    select.value = '1';
  }

  function show(config) {
    on.checked = config.on !== false;
    for (const row of rows) {
      const i = Number(row.dataset.bit);
      row.querySelector('input').checked = ((config.mask >> i) & 1) === 1;
      // un type décoché garde son cran affiché : on le retrouve en le recochant
      if ((config.mask >> i) & 1) row.querySelector('select').value = String((config.levels >> (2 * i)) & 3);
    }
    tidy();
  }

  // grise ce qui n'agit pas : tout quand Sound Guard est coupé, les reprises et les coups répétés sans les sauts
  function tidy() {
    const jumps = rows[0].querySelector('input').checked;
    for (const row of rows) {
      const box = row.querySelector('input');
      const off = !on.checked || ((row.dataset.bit === '1' || row.dataset.bit === '5') && !jumps);
      row.classList.toggle('inactive', off);
      row.querySelector('select').disabled = !on.checked || !box.checked;
    }
  }

  function read() {
    let mask = 0, levels = 0;
    for (const row of rows) {
      const i = Number(row.dataset.bit);
      if (row.querySelector('input').checked) mask |= 1 << i;
      levels |= Number(row.querySelector('select').value) << (2 * i);
    }
    return { on: on.checked, mask, levels };
  }

  function save() {
    tidy();
    browser.storage.local.set({ soundGuard: read() });
  }

  const { soundGuard } = await browser.storage.local.get('soundGuard');
  show(soundGuard && Number.isInteger(soundGuard.mask) ? soundGuard : DEFAULT_CONFIG);
  on.addEventListener('change', save);
  document.getElementById('treatments').addEventListener('change', save);
  document.querySelector('#presets .buttons').addEventListener('click', e => {
    const preset = PRESETS[e.target.value];
    if (!preset) return;
    show({ on: true, ...fromPreset(preset) });
    save();
  });

  const capture = document.getElementById('capture');
  capture.addEventListener('click', () => {
    browser.tabs.sendMessage(tab.id, { type: 'capture' }).catch(() => {});
    document.getElementById('captured').textContent = 'Saving to Downloads/gentle-stream…';
  });

  restart.addEventListener('click', () => {
    browser.tabs.sendMessage(tab.id, { type: 'restart' }).catch(() => {});
  });

  async function refresh() {
    const s = await browser.runtime.sendMessage({ type: 'get-status', tabId: tab.id });
    if (!s) return;
    statusBox.textContent = s.text;
    learning.textContent = s.learning || '';
    restart.disabled = !s.learning;
    capture.disabled = !s.receiving; // un lecteur reçoit du son, même coupé
  }

  document.getElementById('copy').addEventListener('click', async () => {
    await navigator.clipboard.writeText(`${tab.url}\n${statusBox.textContent}`);
    copied.textContent = 'Copied.';
  });

  await refresh();
  setInterval(refresh, 1000);
})();
