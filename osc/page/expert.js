'use strict';
// Le mode expert d'un synthé : tous ses réglages (bank/expert.tsv) en tiroirs, dans l'ordre de son circuit. Les noms sont en anglais, comme sur la machine ;
// les explications (Tips) en français. Une valeur changée remplace celle du son d'origine et se garde dans « expert » ; remise à l'origine, elle s'efface.

const fiches = new Map();   // son → ses réglages et leurs valeurs d'origine, donnés par le serveur
const ficheExpert = son => {
  if (!fiches.has(son)) fiches.set(son, api(`expert?sound=${encodeURIComponent(son)}`).catch(e => { fiches.delete(son); throw e; }));
  return fiches.get(son);
};
let astuces = true;
try { astuces = localStorage.getItem('tips') !== 'off'; } catch { /* navigation privée */ }

// La valeur d'un bouton, de 0 à 1000, écrite dans son unité (les mêmes courbes que bank/Expert.fs et que les plugins).
function ecrireValeur(s, n) {
  const t = n / 1000, etendue = s.max - s.min;
  const v = { log: () => s.min * (s.max / s.min) ** t, square: () => s.min + etendue * t * t, fifth: () => s.min + etendue * t ** 5, fade: () => s.max * (2 * t - 1) ** 3 }[s.kind]?.() ?? s.min + etendue * t;
  const ecrit = (x, chiffres) => x.toLocaleString('fr-FR', { maximumFractionDigits: chiffres }).replace(/^-0$/, '0');
  const fin = x => ecrit(x, Math.abs(x) < 10 ? 2 : Math.abs(x) < 100 ? 1 : 0);
  if (s.unit === 'x%') return ecrit(100 * v, 0) + ' %';
  if (s.unit === '%') return ecrit(v, 0) + ' %';
  if (s.unit === 'dB') return ecrit(v, 1) + ' dB';
  if (s.unit === 'Hz') return v >= 1000 ? ecrit(v / 1000, 1) + ' kHz' : fin(v) + ' Hz';
  if (s.unit === 's') return Math.abs(v) < 1 ? ecrit(1000 * v, 0) + ' ms' : ecrit(v, 1) + ' s';
  return fin(v) + ({ st: ' dt', ct: ' ct', oct: ' oct', '°': '°' }[s.unit] || '');
}

// lire() : les valeurs changées, par clé ; garder(valeurs) les remplace. ouverts : tiroirs dépliés, retenus par la page.
async function tiroirsExpert(hote, son, lire, garder, ouverts) {
  hote.replaceChildren(el('p', { className: 'soft' }, 'Lecture des réglages…'));
  const fiche = await ficheExpert(son);
  const changer = (s, n) => {
    const valeurs = { ...lire() };
    if (n === s.home) delete valeurs[s.key]; else valeurs[s.key] = n;
    garder(valeurs);
    compter();
  };
  const interrupteur = (b, dit, allume) => { b.setAttribute('aria-pressed', allume); dit.textContent = allume ? 'On' : 'Off'; };
  const bouton = s => {
    const valeur = lire()[s.key] ?? s.home;
    if (s.kind === 'switch') {
      const dit = el('span', {}), b = el('button', { type: 'button', className: 'onoff' }, dit, s.name);
      interrupteur(b, dit, valeur === 1);
      b.onclick = () => { const n = b.getAttribute('aria-pressed') === 'true' ? 0 : 1; interrupteur(b, dit, n === 1); changer(s, n); };
      return b;
    }
    if (s.names.length) {
      const choix = el('select', {}, ...s.names.map((nom, i) => new Option(nom, i)));
      choix.value = valeur;
      choix.onchange = () => changer(s, +choix.value);
      return el('label', { className: 'pick' }, s.name, choix);
    }
    const pas = s.kind === 'whole';
    const k = new Knob({ name: s.name, min: pas ? s.min : 0, max: pas ? s.max : 1000, value: valeur, home: s.home, steps: pas && s.max - s.min <= 16, text: n => pas ? String(n) : ecrireValeur(s, n) });
    k.input.addEventListener('input', () => changer(s, +k.input.value));
    return k.element;
  };
  const tiroirs = fiche.drawers.map(d => {
    const compte = el('span', { className: 'count' }), aide = el('p', { className: 'tip' }), dedans = el('div', { className: 'expertknobs' }), nom = d.group + '/' + d.name;
    const t = el('details', {}, el('summary', {}, el('span', {}, d.name), compte), dedans, aide);
    const remplir = () => {   // à l'ouverture seulement : un synthé a jusqu'à 233 réglages
      if (dedans.childElementCount) return;
      dedans.append(...d.settings.map(s => {
        const b = bouton(s), montrer = () => { aide.textContent = `${s.name} : ${s.tip}`; };
        b.addEventListener('pointerenter', montrer); b.addEventListener('focusin', montrer);
        (b.querySelector('input, select') || b).setAttribute('aria-description', s.tip);
        return b;
      }));
    };
    aide.textContent = 'Survolez un réglage, ou touchez-le, pour savoir ce qu’il fait.';
    t.ontoggle = () => { ouverts[t.open ? 'add' : 'delete'](nom); if (t.open) remplir(); };
    if (ouverts.has(nom)) { remplir(); t.open = true; }
    return { ...d, element: t, compte };
  });
  const tips = el('button', { type: 'button', className: 'onoff tips' }), ditTips = el('span', {});
  tips.append('Tips', ditTips);
  const montrerTips = () => { interrupteur(tips, ditTips, astuces); hote.classList.toggle('notips', !astuces); };
  tips.onclick = () => { astuces = !astuces; try { localStorage.setItem('tips', astuces ? 'on' : 'off'); } catch { /* navigation privée */ } montrerTips(); };
  const total = el('span', { className: 'soft' });
  function compter() {
    const changes = lire();
    let tout = 0;
    for (const t of tiroirs) {
      const n = t.settings.filter(s => s.key in changes).length;
      tout += n;
      t.compte.textContent = n ? `${n} changé${n > 1 ? 's' : ''}` : `${t.settings.length} réglage${t.settings.length > 1 ? 's' : ''}`;
      t.compte.classList.toggle('on', n > 0);
    }
    total.textContent = tout ? `${tout} réglage${tout > 1 ? 's' : ''} changé${tout > 1 ? 's' : ''}` : 'Aucun réglage changé';
  }
  compter(); montrerTips();
  const groupes = [...new Set(tiroirs.map(t => t.group))];
  hote.replaceChildren(el('div', { className: 'experthead' }, total, tips),
    ...groupes.flatMap(g => [el('h4', {}, g), ...tiroirs.filter(t => t.group === g).map(t => t.element)]));
}
