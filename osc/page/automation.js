'use strict';
// L'automation de l'atelier : le morceau étalé mesure par mesure, une courbe de tempo, et pour chaque voix ses instruments et une courbe au choix,
// du mixage ou des réglages simples de son synthé (genre « tone: » + clé, bank/Curves.fs).
// Une courbe s'ajoute au réglage simple (bank/Curves.fs) : on garde ici des écarts, on montre la valeur entendue. Chargé avant page.js, qui donne
// le brouillon, les voix (voix) et les fonctions de l'atelier au moment où on s'en sert.
const SANS_COURBES = () => ({ tempo: [], voices: {} });
const GENRES = ['level', 'reverb', 'pan', 'echo'];
const SVG = (nom, attributs = {}, texte) => {
  const e = document.createElementNS('http://www.w3.org/2000/svg', nom);
  for (const [k, v] of Object.entries(attributs)) e.setAttribute(k, v);
  if (texte !== undefined) e.textContent = texte;
  return e;
};
// Les courbes toujours écrites pareil, pour comparer ; une courbe toute plate à sa valeur neutre n'en est pas une.
function propresCourbes(c) {
  const points = (l, neutre) => (l || []).some(p => p.value !== neutre) ? l.map(({ bar, value }) => ({ bar, value })).sort((a, b) => a.bar - b.bar) : [];
  const voices = {};
  for (const v of Object.keys((c && c.voices) || {}).sort()) {
    const x = c.voices[v], n = { ...Object.fromEntries(GENRES.map(k => [k, points(x[k], 0)])), sounds: (x.sounds || []).map(({ bar, sound }) => ({ bar, sound })).sort((a, b) => a.bar - b.bar) };
    n.tone = Object.fromEntries(Object.keys(x.tone || {}).sort().map(k => [k, points(x.tone[k], 0)]).filter(([, l]) => l.length));
    if (n.sounds.length || GENRES.some(k => n[k].length) || Object.keys(n.tone).length) voices[v] = n;
  }
  return { tempo: points(c && c.tempo, 100), voices };
}
const courbesDe = (c, v) => JSON.stringify(propresCourbes(c).voices[v] || null);
const aCourbeEcho = (reglages, v) => (((reglages.curves || {}).voices || {})[v] || {}).echo?.some(p => p.value > 0) || false;

const automation = (() => {
  // genre → nom, plage montrée, ce qu'on écrit, réglage simple qu'elle déplace
  const fixe = (x, cle) => (brouillon.mix[x.voice] || NEUTRE)[cle];
  const COURBES = {
    tempo: { nom: 'Tempo', min: 50, max: 150, dit: n => Math.round(n) + ' %', base: () => brouillon.speed, montre: v => brouillon.speed * v / 100, garde: n => Math.round(n * 100 / brouillon.speed) },
    level: { nom: 'Volume', min: -12, max: 6, dit: n => signe(Math.round(n)) + ' dB', base: x => fixe(x, 'level') },
    reverb: { nom: 'Réverbération', min: -127, max: 127, dit: n => Math.round(n) ? signe(Math.round(n / 1.27)) + ' %' : 'normale', base: x => fixe(x, 'reverb') },
    pan: { nom: 'Place', min: -100, max: 100, dit: n => !Math.round(n) ? 'normale' : (n < 0 ? 'gauche ' : 'droite ') + Math.abs(Math.round(n)), base: x => fixe(x, 'pan') },
    echo: { nom: 'Écho', min: 0, max: 100, dit: n => Math.round(n) ? Math.round(n) + ' %' : 'aucun', base: x => echoDe(atelier, x) },
  };
  // Les réglages simples des synthés que cette voix joue, au début ou plus loin. Ceux à positions n'ont pas de courbe.
  const synthesDe = x => [...new Set([sonDepart(x), ...lire(x, 'sounds').map(s => s.sound)].map(son => (voix.sounds.find(s => s.sound === son) || {}).synth).filter(Boolean))];
  const tonFixe = x => ({ ...SON_NEUTRE, ...((brouillon.mix[x.voice] || {}).tone || (brouillon.sounds[x.voice] ? null : x.tone)) });
  function tonsDe(x) {
    const l = [];
    for (const m of synthesDe(x)) {
      const s = SYNTHES[m], decrits = s && s.reglages;
      const tous = decrits ? s.reglages.filter(k => !k[6]) : m === 'wurlitzer' ? REGLAGES_WURLITZER
        : m === 'moog' ? [...REGLAGES.filter(k => k[0] !== 'movement'), ...VIBRATION.map(([cle, nom, ...k]) => [cle, 'Vibration : ' + nom.toLowerCase(), ...k])] : [];
      for (const [cle, nom, min, dit, , max] of tous) {
        const k = 'tone:' + (decrits ? 'knobs.' + cle : cle);
        if (!l.some(t => t.k === k)) l.push({ k, synthe: s.nom, nom, min, max: max ?? 100, dit: n => dit(Math.round(n)), base: x => decrits ? (tonFixe(x).knobs || {})[cle] || 0 : tonFixe(x)[cle] });
      }
    }
    return l;
  }
  const genreDe = (x, k) => COURBES[k] || tonsDe(x).find(t => t.k === k);
  const genresDe = x => [...GENRES, ...tonsDe(x).map(t => t.k)];
  /// Un autre instrument : les courbes d'un synthé que la voix ne joue plus s'en vont.
  function elaguer(x) {
    const restent = genresDe(x);
    for (const h of mainsDuBloc(x)) {
      const v = c().voices[h.voice];
      if (v && v.tone) v.tone = Object.fromEntries(Object.entries(v.tone).filter(([cle]) => restent.includes('tone:' + cle)));
    }
  }
  let ouvert = false, echelle = 1, montrees = {}, passe = [], choisie = '', entendu = null, redessiner = [];
  try { ouvert = localStorage.getItem('automation') === 'true'; } catch { /* navigation privée */ }
  const large = matchMedia('(min-width: 760px)');   // une courbe demande de la largeur : sur un téléphone, la version simple seulement

  const bars = () => voix.bars, derniere = () => bars()[bars().length - 1].bar;
  const c = () => (brouillon.curves ??= SANS_COURBES());
  const deVoix = x => c().voices[x.voice] || {};
  const lire = (x, k) => (!x ? c().tempo : k.startsWith('tone:') ? (deVoix(x).tone || {})[k.slice(5)] : deVoix(x)[k]) || [];
  function ecrire(x, k, liste) {
    if (!x) c().tempo = liste;
    else for (const h of mainsDuBloc(x)) {
      const v = c().voices[h.voice] || {}, l = liste.map(p => ({ ...p }));
      c().voices[h.voice] = k.startsWith('tone:') ? { ...v, tone: { ...v.tone, [k.slice(5)]: l } } : { ...v, [k]: l };
    }
    if (k === 'sounds') elaguer(x);
    // l'écho de la courbe a les réglages de l'écho du morceau
    if (k === 'echo' && liste.some(p => p.value > 0)) regler(atelier, x, echoActuel(atelier));
    garder();
  }
  const retenir = () => { passe.push(JSON.stringify(c())); if (passe.length > 100) passe.shift(); };
  const change = x => mainsDuBloc(x).some(h => courbesDe(brouillon.curves, h.voice) !== courbesDe(voix.curves, h.voice));
  const tempoChange = () => JSON.stringify(propresCourbes(brouillon.curves).tempo) !== JSON.stringify(propresCourbes(voix.curves).tempo);
  function annuler() {
    const avant = passe.pop();
    if (avant) brouillon.curves = JSON.parse(avant);
    garder(); montrerVoix(); dit(avant ? 'Annulé.' : 'Rien à annuler.');
  }
  const dit = t => { const o = $('curveSays'); if (o) o.textContent = t; };

  // ---- la géométrie : chaque mesure a la même largeur
  let largeur = 600;
  const rang = bar => Math.max(0, bars().findIndex(b => b.bar === bar));
  const X = bar => rang(bar) / bars().length * largeur;
  const mesureA = x => bars()[Math.max(0, Math.min(bars().length - 1, Math.round(x / largeur * bars().length)))].bar;

  function regle() {
    const s = SVG('svg', { width: largeur, height: 36, role: 'img', 'aria-label': `${bars().length} mesures, ${voix.passages.length} passages` });
    const pas = [1, 2, 4, 8, 16, 32, 64].find(p => p * largeur / bars().length >= 34) || 128;
    bars().forEach((b, i) => { if (i % pas === 0) s.append(SVG('text', { x: X(b.bar) + 3, y: 31 }, b.bar)); });
    const l = voix.passages.filter(p => bars().some(b => b.bar === p.bar));
    l.forEach((p, i) => {
      const fin = i + 1 < l.length ? X(l[i + 1].bar) : largeur, place = Math.floor((fin - X(p.bar) - 8) / 6.2);
      const g = SVG('g');
      g.append(SVG('title', {}, `Mesure ${p.bar} : ${p.text}`), SVG('line', { x1: X(p.bar), x2: X(p.bar), y1: 0, y2: 36, class: 'passage' }));
      if (p.text && place > 3) g.append(SVG('text', { x: X(p.bar) + 4, y: 12, class: 'passage' }, p.text.length > place ? p.text.slice(0, place - 1) + '…' : p.text));
      s.append(g);
    });
    return s;
  }

  function courbe(x, k, nom) {
    const g = x ? genreDe(x, k) : COURBES[k], haut = 78, montre = g.montre || (v => g.base(x) + v), garde = g.garde || (n => n - g.base(x));
    const borne = n => Math.max(g.min, Math.min(g.max, n));
    const Y = n => haut - 8 - (borne(n) - g.min) / (g.max - g.min) * (haut - 16), valeurA = y => Math.round(borne(g.min + (haut - 8 - y) / (haut - 16) * (g.max - g.min)));
    const s = SVG('svg', { width: largeur, height: haut, class: 'curve', role: 'group', 'aria-label': `${g.nom}, ${nom}` });
    const neutre = k === 'tempo' ? 100 : 0;
    let saisi = 0, appui = { bar: 0, quand: 0 };   // quand le dernier point a été posé, et le dernier appui sur un point
    const parle = p => dit(`${nom}, ${g.nom.toLowerCase()} : ${g.dit(borne(montre(p.value)))} à la mesure ${p.bar}`);
    function tirer(p, e, pose) {   // suit le doigt ou la souris jusqu'au lâcher
      e.preventDefault();
      s.setPointerCapture(e.pointerId);
      const avant = JSON.stringify(lire(x, k));
      s.onpointermove = m => {
        const r = s.getBoundingClientRect(), bar = mesureA(m.clientX - r.left), l = lire(x, k);
        if (!l.some(q => q !== p && q.bar === bar)) p.bar = bar;
        p.value = garde(valeurA(m.clientY - r.top));
        parle(p); dessiner(p);
      };
      s.onpointerup = s.onpointercancel = () => {
        s.onpointermove = s.onpointerup = s.onpointercancel = null;
        if (JSON.stringify(lire(x, k)) !== avant) ecrire(x, k, [...lire(x, k)].sort((a, b) => a.bar - b.bar)); else if (!pose) passe.pop();
        fini(p);
      };
    }
    function fini(p) { dessiner(); resumer(); marquer(x); if (p) s.querySelector(`[data-bar="${p.bar}"]`)?.focus(); }
    const enlever = p => { retenir(); ecrire(x, k, lire(x, k).filter(q => q.bar !== p.bar)); dit('Point enlevé.'); fini(); };
    function dessiner() {
      const l = [...lire(x, k)].sort((a, b) => a.bar - b.bar), fixee = Y(montre(neutre));
      s.replaceChildren();
      for (const p of voix.passages) s.append(SVG('line', { x1: X(p.bar), x2: X(p.bar), y1: 0, y2: haut, class: 'passage' }));
      s.append(SVG('line', { x1: 0, x2: largeur, y1: fixee, y2: fixee, class: 'flat' }));
      if (l.length) s.append(SVG('polyline', { points: `0,${Y(montre(l[0].value))} ` + l.map(p => `${X(p.bar)},${Y(montre(p.value))}`).join(' ') + ` ${largeur},${Y(montre(l[l.length - 1].value))}` }));
      for (const p of lire(x, k)) {
        const r = SVG('circle', { cx: X(p.bar), cy: Y(montre(p.value)), r: 6, tabindex: 0, role: 'button', 'data-bar': p.bar, 'aria-label': `${g.nom} ${g.dit(borne(montre(p.value)))}, mesure ${p.bar}` });
        r.onpointerdown = e => { if (e.button) return; e.stopPropagation();
          // deux appuis de suite sur le même point : les points sont redessinés entre les deux, le navigateur ne dit pas toujours « dblclick »
          const double = appui.bar === p.bar && Date.now() - appui.quand < 450 && Date.now() - saisi > 800;
          appui = { bar: p.bar, quand: Date.now() };
          if (double) { e.preventDefault(); enlever(p); return; }
          r.focus({ focusVisible: false }); retenir(); tirer(p, e); };
        r.onkeydown = e => {
          const de = { ArrowUp: [0, 1], ArrowDown: [0, -1], ArrowLeft: [-1, 0], ArrowRight: [1, 0] }[e.key];
          if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); enlever(p); }
          else if (de) {
            e.preventDefault(); retenir();
            const b = bars()[Math.max(0, Math.min(bars().length - 1, rang(p.bar) + de[0]))].bar;
            const n = { bar: lire(x, k).some(q => q !== p && q.bar === b) ? p.bar : b, value: garde(borne(Math.round(montre(p.value)) + de[1])) };
            ecrire(x, k, lire(x, k).map(q => q === p ? n : q).sort((a, b) => a.bar - b.bar));
            parle(n); fini(n);
          }
        };
        s.append(r);
      }
      if (entendu) s.append(SVG('line', { x1: X(entendu), x2: X(entendu), y1: 0, y2: haut, class: 'heard' }));
    }
    s.onpointerdown = e => {   // un clic à côté d'un point en ajoute un ; le premier d'une courbe laisse le début comme il est
      if (e.button) return;
      const r = s.getBoundingClientRect(), bar = mesureA(e.clientX - r.left), p = { bar, value: garde(valeurA(e.clientY - r.top)) }, l = lire(x, k).filter(q => q.bar !== bar);
      if (lire(x, k).length >= 64) { dit('Une courbe a 64 points au plus.'); return; }
      retenir();
      const debut = bars()[0].bar;
      ecrire(x, k, [...(l.length || bar === debut ? l : [{ bar: debut, value: neutre }]), p].sort((a, b) => a.bar - b.bar));
      saisi = Date.now();
      const mien = lire(x, k).find(q => q.bar === bar);
      parle(mien); dessiner(); tirer(mien, e, true);
    };
    dessiner();
    redessiner.push(dessiner);
    return s;
  }

  // ---- les instruments d'une voix, l'un après l'autre
  const sonDepart = x => brouillon.sounds[x.voice] || x.original;
  function rubans(x) {
    const l = [{ bar: bars()[0].bar, sound: sonDepart(x) }, ...lire(x, 'sounds')], s = SVG('svg', { width: largeur, height: 26, class: 'sounds' });
    l.forEach((b, i) => {
      const a = X(b.bar) + (i ? 1 : 0), large = (i + 1 < l.length ? X(l[i + 1].bar) : largeur) - a - 1, nom = nomMontre(b.sound), place = Math.floor((large - 12) / 6.4);
      const g = SVG('g', { role: 'button', tabindex: 0, 'aria-label': `${x.name} : ${nom}, à partir de la mesure ${b.bar}. Changer les instruments.` });
      g.append(SVG('title', {}, `${nom}, mesure ${b.bar}`), SVG('rect', { x: a, y: 1, width: Math.max(2, large), height: 24, rx: 3 }));
      if (place > 2) g.append(SVG('text', { x: a + 7, y: 17 }, nom.length > place ? nom.slice(0, place - 1) + '…' : nom));
      g.onclick = () => ouvrirSons(x);
      g.onkeydown = e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); ouvrirSons(x); } };
      s.append(g);
    });
    return s;
  }
  const ouvrirSons = x => { choisie = choisie === x.voice ? '' : x.voice; montrer(); if (choisie) document.querySelector('.changes button, .changes input')?.focus(); };
  // Assez de musique devant et derrière pour préparer l'autre son : les mêmes règles que le serveur (Music.fs, CourbesBornees).
  function mesureLibre(x) {
    const at = b => bars()[rang(b)].at, prises = [...new Set(Object.values(c().voices).flatMap(v => (v.sounds || []).map(s => s.bar)))], siennes = lire(x, 'sounds').map(s => s.bar);
    const permise = b => b.at >= 11 && b.at <= voix.length - 21 && !siennes.includes(b.bar) && prises.every(p => p === b.bar || Math.abs(at(p) - b.at) >= 12);
    const apres = siennes.length ? at(Math.max(...siennes)) : 0, debuts = voix.passages.map(p => p.bar);
    return bars().find(b => b.at > apres && debuts.includes(b.bar) && permise(b)) || bars().find(b => b.at > apres && permise(b)) || bars().find(permise);
  }
  function changements(x) {
    const sons = lire(x, 'sounds'), mettre = l => { retenir(); ecrire(x, 'sounds', l.sort((a, b) => a.bar - b.bar)); montrer(); resumer(); marquer(x); };
    const lignes = sons.map((s, i) => {
      const mesure = el('input', { type: 'number', min: bars()[0].bar, max: derniere(), value: s.bar }), choix = el('div'), enleve = el('button', { type: 'button' }, 'Enlever');
      mesure.onchange = () => {
        const b = +mesure.value;
        if (!bars().some(q => q.bar === b) || sons.some(q => q !== s && q.bar === b)) { mesure.value = s.bar; dit('Cette mesure n’est pas libre.'); return; }
        mettre(sons.map(q => q === s ? { ...q, bar: b } : q));
      };
      enleve.onclick = () => mettre(sons.filter(q => q !== s));
      montrerSons(choix, { key: `${x.voice} · ${i}`, families: Object.keys(FAMILLES), wanted: s.sound, original: x.original, mono: x.mono, lowest: x.lowest, highest: x.highest,
        sounds: voix.sounds.filter(q => FAMILLES[q.family] && nomSon(q.sound) || q.sound === s.sound || q.sound === x.original), pick: son => mettre(sons.map(q => q === s ? { ...q, sound: son } : q)) });
      return el('li', {}, el('label', {}, 'À la mesure', mesure), choix, enleve);
    });
    const ajoute = el('button', { type: 'button' }, sons.length ? 'Ajouter un autre changement' : 'Changer d’instrument en cours de morceau'), ferme = el('button', { type: 'button' }, 'Fermer');
    ajoute.onclick = () => {
      const b = mesureLibre(x);
      if (!b) { dit('Il n’y a plus de place pour un changement d’instrument dans ce morceau.'); return; }
      const avant = [...sons].filter(s => s.bar < b.bar).pop();
      mettre([...sons, { bar: b.bar, sound: avant ? avant.sound : sonDepart(x) }]);
      dit(`Un changement est posé à la mesure ${b.bar} : choisissez son instrument.`);
    };
    ferme.onclick = () => { choisie = ''; montrer(); };
    return el('div', { className: 'changes' }, el('p', {}, el('b', {}, x.name), ` commence avec : ${nomMontre(sonDepart(x))}. Le son du début et les réglages des synthés se choisissent plus bas.`),
      el('ol', {}, ...lignes), el('div', { className: 'ends' }, ajoute, ferme));
  }

  const marquer = x => { if (x) document.querySelectorAll('#timeline .lane').forEach(l => { if (l.dataset.voice === x.voice) l.classList.toggle('changed', change(x)); }); montrerChoix(); };
  const montrerChoix = () => document.querySelectorAll('#timeline select[data-voice]').forEach(s => { for (const o of s.options) o.textContent = o.dataset.nom + (lire({ voice: s.dataset.voice }, o.value).length ? ' •' : ''); });
  const option = (nom, k) => { const o = new Option(nom, k); o.dataset.nom = nom; return o; };

  function montrer() {
    const actif = ouvert && large.matches;
    $('modes').hidden = !large.matches || !bars().length;
    $('simpleMode').setAttribute('aria-pressed', !actif); $('automationMode').setAttribute('aria-pressed', actif);
    const n = propresCourbes(brouillon.curves), aDesCourbes = n.tempo.length || Object.keys(n.voices).length;
    $('curvesKept').hidden = actif || !aDesCourbes;
    $('curvesKept').textContent = large.matches ? 'Cette version change au fil des mesures. Ici, un réglage monte ou descend toute sa courbe ; l’automation la montre.'
      : 'Cette version change au fil des mesures. Un réglage monte ou descend toute sa courbe ; pour la voir, ouvrez l’atelier sur un écran plus large.';
    $('timeline').hidden = !actif;
    redessiner = [];
    if (!actif || !bars().length) { $('lanes').replaceChildren(); return; }
    const defile = $('lanes').querySelector('.scroll'), gauche = defile ? defile.scrollLeft : 0;
    const visible = Math.max(360, $('lanes').clientWidth - 176);
    largeur = Math.round(visible * echelle);
    const noms = el('div', { className: 'names' }, el('div', { className: 'lane rule' }, 'Passages et mesures')), pistes = el('div', { className: 'scroll' }, el('div', { className: 'lane rule' }, regle()));
    const effacer = (x, k) => {
      const b = el('button', { type: 'button', className: 'clear' }, 'Effacer la courbe');
      b.onclick = () => { if (!lire(x, k).length) { dit('Cette courbe est déjà vide.'); return; } retenir(); ecrire(x, k, []); montrer(); resumer(); dit('Courbe effacée.'); };
      return b;
    };
    noms.append(el('div', { className: 'lane tempo' }, el('h4', {}, 'Tout le morceau'), el('span', { className: 'soft' }, 'Tempo'), effacer(null, 'tempo')));
    pistes.append(el('div', { className: 'lane tempo' }, courbe(null, 'tempo', 'Tout le morceau')));
    for (const x of voiceBlocks(voix.voices, brouillon.together)) {
      const tons = tonsDe(x), genres = genresDe(x);
      if (!genres.includes(montrees[x.voice])) montrees[x.voice] = genres.find(g => lire(x, g).length) || 'level';
      const k = montrees[x.voice];
      const s = el('select', { ariaLabel: 'Courbe montrée : ' + x.name }, el('optgroup', { label: 'Mixage' }, ...GENRES.map(g => option(COURBES[g].nom, g))),
        ...[...new Set(tons.map(t => t.synthe))].map(nom => el('optgroup', { label: nom }, ...tons.filter(t => t.synthe === nom).map(t => option(t.nom, t.k)))));
      s.dataset.voice = x.voice; s.value = k;
      s.onchange = () => { montrees[x.voice] = s.value; montrer(); };
      const nom = el('div', { className: 'lane' }, el('h4', { title: x.name }, x.name), s, effacer(x, k)), piste = el('div', { className: 'lane' }, rubans(x), courbe(x, k, x.name));
      for (const d of [nom, piste]) { d.dataset.voice = x.voice; d.classList.toggle('changed', change(x)); d.classList.toggle('open', choisie === x.voice); }
      noms.append(nom); pistes.append(piste);
    }
    const x = voiceBlocks(voix.voices, brouillon.together).find(x => x.voice === choisie);
    $('lanes').replaceChildren(noms, pistes);
    $('soundChanges').replaceChildren(...(x ? [changements(x)] : []));
    pistes.scrollLeft = gauche;
    $('zoomOut').disabled = echelle <= 1; $('zoomIn').disabled = echelle >= 8;
    montrerChoix();
  }
  // Le curseur : où en est le stream, quand ce morceau y passe (avec le retard de ce spectateur, s'il est connu).
  async function ecouter() {
    if (ouvert && large.matches && !document.hidden && voix && !$('edit').hidden) {
      try {
        const j = await api('schedule'), s = j.schedule, ici = s.playing && !s.paused && s.now && s.now.piece.movement === brouillon.movement;
        suivi = ici ? { s, depuis: performance.now(), retard: j.delay || 0 } : null;
      } catch { suivi = null; }
    } else suivi = null;
    setTimeout(ecouter, 5000);
  }
  let suivi = null;
  setInterval(() => {
    let bar = null;
    if (suivi) {
      const p = suivi.s.position + ((performance.now() - suivi.depuis) / 1000 - suivi.retard) * suivi.s.speed / 100, b = suivi.s.now.bars.filter(b => b.at <= p + 0.05).pop();
      bar = b && p <= suivi.s.duration ? b.bar : null;
    }
    if (bar === entendu) return;
    entendu = bar;
    $('heardBar').textContent = bar ? `Ce morceau passe sur le stream : mesure ${bar}` : '';
    document.querySelectorAll('#timeline line.heard').forEach(l => l.remove());
    if (bar) document.querySelectorAll('#timeline svg.curve').forEach(s => s.append(SVG('line', { x1: X(bar), x2: X(bar), y1: 0, y2: 78, class: 'heard' })));
  }, 200);

  const passer = oui => { ouvert = oui; try { localStorage.setItem('automation', oui); } catch { /* navigation privée */ } montrer(); };
  document.addEventListener('DOMContentLoaded', () => {
    $('simpleMode').onclick = () => passer(false);
    $('automationMode').onclick = () => passer(true);
    $('curveUndo').onclick = annuler;
    $('zoomIn').onclick = () => { echelle = Math.min(8, echelle * 2); montrer(); };
    $('zoomOut').onclick = () => { echelle = Math.max(1, echelle / 2); montrer(); };
    let avant = 0;
    new ResizeObserver(([e]) => { const l = Math.round(e.contentRect.width); if (voix && l && l !== avant) { avant = l; montrer(); } }).observe($('edit'));
    ecouter();
  });
  return { montrer, elaguer, ouvrir: () => { ouvert = true; montrer(); }, change, tempoChange, redessiner: () => redessiner.forEach(f => f()), neuf: () => { passe = []; montrees = {}; choisie = ''; } };
})();
