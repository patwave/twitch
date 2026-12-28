'use strict';
// L'atelier : le brouillon reste dans ce navigateur (localStorage) ; le serveur ne le reçoit qu'à l'envoi.
// Tout texte venu du serveur passe par textContent, jamais par du HTML.
const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...enfants) => { const e = Object.assign(document.createElement(tag), props); e.append(...enfants); return e; };
const NEUTRE = { level: 0, reverb: 0, pan: 0 };

// Noms français des sons du catalogue. '' : variante d'un autre son, pas proposée.
const NOMS = {
  'solo-violin': 'Violon solo', 'solo-violin-vsco': 'Violon solo, vibré', 'solo-violin-vsco-natural': 'Violon solo, naturel', 'solo-violin-vsco-bow': '', 'solo-violin-vsco-bow-2': '', 'solo-violin-vsco-bow-3': '', 'solo-violin-vsco-tuned': '',
  'solo-viola': 'Alto solo', 'solo-cello': 'Violoncelle solo', 'double-bass': 'Contrebasse solo', 'strings': 'Orchestre à cordes', 'slow-strings': 'Cordes lentes', 'pizzicato-strings': 'Cordes pincées', 'tremolo-strings': 'Cordes en trémolo',
  'violin-section': 'Violons', 'viola-section': 'Altos', 'cello-section': 'Violoncelles', 'contrabass': 'Contrebasses', 'violin-section-pizz': 'Violons pincés',
  'violin-section-stroke': 'Violons, archet court', 'violin-section-stroke-2': '', 'viola-section-stroke': 'Altos, archet court', 'cello-section-stroke': 'Violoncelles, archet court',
  'harpsichord': 'Clavecin', 'organ': 'Orgue', 'piano': 'Piano', 'grand-piano': 'Piano à queue', 'ravel': 'Piano de concert',
  'moog-bass': 'Moog basse', 'moog-lead': 'Moog solo', 'moog-soft': 'Moog doux',
  'flute': 'Flûte', 'oboe': 'Hautbois', 'clarinet': 'Clarinette', 'bassoon': 'Basson', 'french-horn': 'Cor', 'trumpet': 'Trompette', 'timpani': 'Timbales',
};
const MOTS = { vibraphone: 'Vibraphone', 'vibraphone-no-trem': 'Vibraphone sans trémolo', 'bowed-glass': 'Verre frotté', 'bright-saw-stack': 'Synthé brillant', 'mystery-pad': 'Nappe mystérieuse', fiddle: 'Violon folk', 'slow-strings': 'Cordes très lentes' };
const FAMILLES = { keyboards: 'Claviers', mallets: 'Lames', strings: 'Cordes', winds: 'Vents', percussion: 'Percussions', voices: 'Voix', synths: 'Synthés', effects: 'Effets' };
// Catégories des synthés (« Moog · bass ») ; un son de synthé garde le nom de son auteur.
const CATEGORIES = { bass: 'basses', lead: 'solos', pads: 'nappes', strings: 'cordes', brass: 'cuivres', woodwind: 'bois', keys: 'claviers', bells: 'cloches', arpeggios: 'arpèges', drums: 'batterie', effects: 'effets' };
const nomGroupe = g => { const [synthe, c] = g.split(' · '); return c ? `${synthe}, ${CATEGORIES[c] || c}` : synthe; };
const nomSon = s => {
  if (NOMS[s] !== undefined) return NOMS[s];
  const court = s.replace(/^(fluidr3-gm|generaluser-gs)-([\d]+-)*/, '');
  return MOTS[court] || court.replace(/-/g, ' ');
};

// Son d'un synthé, en écarts autour du son choisi (bank/SynthTone.fs). dynamics se règle au dock seulement : celui de la version de départ reste.
const SON_NEUTRE = { brightness: 0, attack: 0, length: 0, dynamics: 50, glide: 0, lfoTarget: 'pitch', lfoRate: 75, lfoDepth: 0, lfoRamp: 40 };
const ecart = (moins, plus) => n => !n ? 'normale' : `${n < 0 ? moins : plus} ${Math.abs(n)}`;
const REGLAGES = [
  ['brightness', 'Brillance', -100, ecart('sombre', 'brillante')],
  ['attack', 'Attaque', -100, ecart('nette', 'douce')],
  ['length', 'Durée', -100, ecart('courte', 'longue')],
  ['glide', 'Glissé', 0, n => n ? n + ' %' : 'normal'],
];
const nombre = n => n.toLocaleString('fr-FR', { maximumFractionDigits: 1 });
const VIBRATION = [   // vitesse et rampe : les formules de bank/SynthTone.fs
  ['lfoDepth', 'Force', 0, n => n ? n + ' %' : 'aucune'],
  ['lfoRate', 'Vitesse', 0, n => nombre(0.2 * 60 ** (n / 100)) + ' par seconde'],
  ['lfoRamp', 'Rampe', 0, n => n ? 'arrive en ' + nombre(5 * (n / 100) ** 2) + ' s' : 'tout de suite'],
];
const VIBRE = [['pitch', 'la hauteur'], ['brightness', 'la brillance'], ['volume', 'le volume']];
// Le mixage d'une voix, toujours écrit pareil, pour comparer : null si rien n'est changé.
const propre = m => {
  if (!m) return null;
  let tone = m.tone ? Object.fromEntries(Object.entries(SON_NEUTRE).map(([k, n]) => [k, m.tone[k] ?? n])) : null;
  if (tone && !tone.lfoDepth) tone = { ...tone, lfoTarget: SON_NEUTRE.lfoTarget, lfoRate: SON_NEUTRE.lfoRate, lfoRamp: SON_NEUTRE.lfoRamp };
  if (tone && JSON.stringify(tone) === JSON.stringify(SON_NEUTRE)) tone = null;
  const p = { level: m.level || 0, reverb: m.reverb || 0, pan: m.pan || 0, tone };
  return p.level || p.reverb || p.pan || tone ? p : null;
};

let fichiers = null, recoit = false;
let morceaux = [], voix = null, moi = { login: '' }, attente = 0;
let brouillon = { movement: '', from: 0, sounds: {}, mix: {}, keywords: '' };
try { const lu = JSON.parse(localStorage.getItem('draft')); if (lu && typeof lu.movement === 'string') brouillon = { ...brouillon, ...lu }; } catch { /* rien de gardé */ }
const garder = () => { try { localStorage.setItem('draft', JSON.stringify(brouillon)); } catch { /* navigation privée */ } };

async function api(chemin, corps) {
  const r = await fetch('api/' + chemin, corps === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(corps) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || 'Le serveur ne répond pas.');
  return j;
}
let effacer = 0;
const dire = (texte, mal) => {
  $('message').textContent = texte;
  $('message').className = mal ? 'bad' : '';
  clearTimeout(effacer);
  // une erreur reste jusqu'au message suivant
  if (!mal) effacer = setTimeout(() => { $('message').textContent = ''; }, 8000);
};
const essayer = f => async (...a) => { try { await f(...a); } catch (e) { dire(e.message, true); } };

// ---- 1. le morceau
const montrerArbre = pieceTree($('works'), 'folders');
function montrerMorceaux() {
  const mots = plain($('search').value).split(/\s+/).filter(Boolean);
  const bouton = (m, petit, version) => ({ composer: m.composer, group: m.group, current: false, line: () => {
    const b = el('button', { type: 'button', title: m.title }, m.short, ...(petit ? [el('small', {}, petit)] : []));
    b.onclick = essayer(() => ouvrir(m.movement, version, true));
    return el('li', {}, b);
  } });
  const lignes = [];
  for (const m of morceaux) {
    const n = m.versions.length, nom = plain(m.composer + ' ' + m.title);
    if (mots.every(w => nom.includes(w))) { lignes.push(bouton(m, n ? `${n} arrangement${n > 1 ? 's' : ''}` : '', 0)); continue; }
    // sinon par ses arrangements : leurs auteurs, leurs mots clés ; un clic part de cette version
    for (const a of m.versions) {
      const t = nom + ' ' + plain([...a.authors, ...a.keywords].join(' '));
      if (mots.every(w => t.includes(w))) lignes.push(bouton(m, `version de ${a.authors.join(', ')} (n° ${a.id})`, a.id));
    }
  }
  montrerArbre(lignes, mots.length > 0);
  if (!lignes.length) $('works').append(el('li', { className: 'soft' }, 'Rien trouvé.'));
}

async function ouvrir(movement, from, neuf) {
  dire('');
  const v = await api(`voices?movement=${encodeURIComponent(movement)}&from=${from}`);
  voix = v;
  if (neuf) {
    // on part des sons et du mixage de la version choisie
    brouillon = { movement, from, sounds: {}, mix: {}, keywords: brouillon.movement === movement ? brouillon.keywords : '' };
    for (const x of v.voices) {
      if (x.chosen) brouillon.sounds[x.voice] = x.chosen;
      const m = propre(x.mix);
      if (m) brouillon.mix[x.voice] = m;
    }
    garder();
  }
  const m = morceaux.find(x => x.movement === movement);
  $('pieceTitle').textContent = v.title;
  $('pieceComposer').textContent = m ? m.composer : '';
  const versions = m ? m.versions : [];
  $('fromLine').hidden = !versions.length;
  $('from').replaceChildren(new Option('la version d’origine', 0), ...versions.map(a => new Option(`la version de ${a.authors.join(', ')} (n° ${a.id})`, a.id)));
  $('from').value = from;
  $('keywords').value = brouillon.keywords;
  $('choose').hidden = true;
  $('edit').hidden = false;
  montrerVoix();
}

// ---- 2. les instruments
const change = x => (brouillon.sounds[x.voice] || '') !== x.chosen || JSON.stringify(propre(brouillon.mix[x.voice])) !== JSON.stringify(propre(x.mix));
const synthe = x => { const s = voix.sounds.find(s => s.sound === (brouillon.sounds[x.voice] || x.original)); return !!s && s.mono; };   // un son du Moog
// Change le mixage d'une voix dans le brouillon.
const regler = (x, quoi) => {
  const m = propre({ ...NEUTRE, ...brouillon.mix[x.voice], ...quoi });
  if (m) brouillon.mix[x.voice] = m; else delete brouillon.mix[x.voice];
  garder();
};
// Remplit le rail d'un curseur entre sa valeur d'origine (0) et son réglage.
const remplir = r => {
  const place = n => 100 * (n - r.min) / (r.max - r.min), a = place(Math.max(0, +r.min)), b = place(+r.value);
  r.style.setProperty('--a', Math.min(a, b) + '%'); r.style.setProperty('--b', Math.max(a, b) + '%');
};
// Où l'on en est : 0 le morceau, 1 les instruments, 2 l'envoi.
const etape = n => [...$('steps').children].forEach((li, i) => {
  li.className = i < n ? 'done' : i === n ? 'now' : '';
  if (i === n) li.setAttribute('aria-current', 'step'); else li.removeAttribute('aria-current');
});
const depliees = new Set();   // voix dont le volet « Son du Moog » est ouvert

// Le volet des réglages d'un synthé, réécrit quand un choix en montre ou en cache d'autres.
function voletSon(x, volet, change) {
  const son = () => ({ ...SON_NEUTRE, ...(brouillon.mix[x.voice] || {}).tone });
  const mettre = quoi => { regler(x, { tone: { ...son(), ...quoi } }); change(); origine.hidden = !(brouillon.mix[x.voice] || {}).tone; };
  const curseur = ([cle, nom, min, dit], ensuite) => {
    const o = el('output', {}, dit(son()[cle])), r = el('input', { type: 'range', min, max: 100, step: 1 });
    r.value = son()[cle];
    remplir(r);
    r.oninput = () => { remplir(r); mettre({ [cle]: +r.value }); o.textContent = dit(+r.value); if (ensuite) ensuite(); };
    return el('label', {}, nom, o, r);
  };
  const origine = el('button', { type: 'button', hidden: !(brouillon.mix[x.voice] || {}).tone }, 'Son d’origine');
  origine.onclick = () => { regler(x, { tone: null }); change(); voletSon(x, volet, change); };
  const cible = el('select', {}, ...VIBRE.map(([v, nom]) => new Option(nom, v)));
  cible.value = son().lfoTarget;
  cible.onchange = () => mettre({ lfoTarget: cible.value });
  // sans vibration, seule sa force se montre
  const [force, ...suite] = VIBRATION.map(k => curseur(k, k[0] === 'lfoDepth' ? () => montrer() : null)), vibre = [...suite, el('label', {}, 'Ce qui vibre', cible)];
  const montrer = () => vibre.forEach(v => { v.hidden = !son().lfoDepth; });
  montrer();
  volet.hidden = !synthe(x);
  volet.open = depliees.has(x.voice);
  volet.ontoggle = () => depliees[volet.open ? 'add' : 'delete'](x.voice);
  volet.replaceChildren(
    el('summary', {}, el('img', { src: 'moog.webp', width: 880, height: 428, alt: '' }), el('span', {}, el('strong', {}, 'Minimoog'), el('span', { className: 'soft' }, 'Synthétiseur des années 70'))),
    el('div', { className: 'sliders' }, ...REGLAGES.map(k => curseur(k))),
    el('fieldset', {}, el('legend', {}, 'Vibration'), el('div', { className: 'sliders' }, force, ...vibre)),
    el('div', { className: 'foot' }, el('p', { className: 'soft' }, 'Ici, un logiciel libre, le ', el('a', { href: 'https://github.com/idlefoundry/ca-72', target: '_blank', rel: 'noopener noreferrer' }, 'CA-72'), ', imite son son.'), origine));
}

// Le même choix de son que dans le dock (soundPicker, dans tree.js), avec les mots de cette page.
const montrerSons = soundPicker({
  kind: k => k === 'Synths' ? 'Synthés' : 'Instruments', group: s => s.kind === 'Synths' ? nomGroupe(s.group) : FAMILLES[s.family] || s.family,
  name: s => nomSon(s.sound) || s.sound, original: 'd’origine', showOriginal: true, outOfRange: 'notes hors de portée', none: 'Aucun son trouvé.',
  find: 'Chercher un son : basse, flûte, cordes…', choose: 'Choisir un son', previous: 'Son précédent', next: 'Son suivant',
  oneNote: 'Pas de Moog ici : il ne joue qu’une note à la fois, et cette voix joue des accords.',
});

function montrerVoix() {
  $('voices').replaceChildren(...voix.voices.map(x => {
    const bloc = el('div', { className: 'voice' }), titre = el('h3', {}, x.name), alerte = el('p', { className: 'warn', hidden: true });
    const choix = el('div'), joue = () => brouillon.sounds[x.voice] || x.original;
    const volet = el('details', { className: 'tone' });
    const verifier = () => {
      const s = voix.sounds.find(s => s.sound === joue());
      alerte.hidden = !s || s.sound === x.original || s.lowest < 0 || x.lowest < 0 || (s.lowest <= x.lowest && s.highest >= x.highest);
      alerte.textContent = alerte.hidden ? '' : 'Certaines notes sont hors de portée de cet instrument : on ne les entendra pas.';
      bloc.classList.toggle('changed', change(x));
      resumer();
    };
    const choisir = () => montrerSons(choix, { key: x.voice, families: Object.keys(FAMILLES), wanted: joue(), original: x.original, mono: x.mono, lowest: x.lowest, highest: x.highest,
      sounds: voix.sounds.filter(s => FAMILLES[s.family] && nomSon(s.sound) || s.sound === joue() || s.sound === x.original),
      pick: son => {
        if (son === x.original) delete brouillon.sounds[x.voice]; else brouillon.sounds[x.voice] = son;
        regler(x, { tone: null });   // réglés pour un autre son
        choisir(); voletSon(x, volet, verifier); verifier();
      } });
    choisir();
    const curseur = (cle, nom, min, max, dit) => {
      const o = el('output'), r = el('input', { type: 'range', min, max, step: 1 });
      r.value = (brouillon.mix[x.voice] || NEUTRE)[cle];
      o.textContent = dit(+r.value);
      remplir(r);
      r.oninput = () => {
        remplir(r);
        regler(x, { [cle]: +r.value });
        o.textContent = dit(+r.value);
        verifier();
      };
      return el('label', {}, nom, o, r);
    };
    const signe = n => (n > 0 ? '+' : '') + n;
    voletSon(x, volet, verifier);
    const mixage = el('div', { className: 'sliders' },
      curseur('level', 'Volume', -12, 6, n => signe(n) + ' dB'),
      curseur('reverb', 'Réverbération', -127, 127, n => n ? signe(Math.round(n / 1.27)) + ' %' : 'normale'),
      curseur('pan', 'Place', -100, 100, n => !n ? 'normale' : (n < 0 ? 'vers la gauche ' : 'vers la droite ') + Math.abs(n)));
    bloc.append(el('header', {}, titre), el('div', {}, el('div', { className: 'instrument' }, choix, volet, alerte), mixage));
    verifier();
    return bloc;
  }));
  resumer();
}

function resumer() {
  if (!voix) return;
  const n = voix.voices.filter(change).length;
  $('summary').textContent = n ? `${n} voix changée${n > 1 ? 's' : ''}` : 'Rien de changé pour l’instant';
  $('send').disabled = !n;
  $('edit').classList.toggle('ready', n > 0);
  if (!$('edit').hidden) etape(n ? 2 : 1);
}

// ---- 3. l'envoi, le compte
function montrerCompte() {
  $('login').hidden = !!moi.login || !moi.code;
  $('mine').hidden = !moi.login || !(moi.mine || []).length;
  if (moi.login) {
    const b = el('button', { type: 'button' }, 'Se déconnecter');
    b.onclick = essayer(async () => { moi = await api('logout', {}); montrerCompte(); });
    $('account').replaceChildren(el('span', {}, moi.login + ' '), b);
  } else if (!moi.code) {
    const b = el('button', { type: 'button', className: 'primary' }, 'Se connecter avec Twitch');
    b.onclick = essayer(connecter);
    $('account').replaceChildren(b);
  } else $('account').replaceChildren();
  if (moi.code) {
    // seule une adresse de Twitch est ouverte
    const sur = moi.url.startsWith('https://www.twitch.tv/');
    $('loginCode').replaceChildren(el('p', {}, sur ? el('a', { href: moi.url, target: '_blank', rel: 'noopener noreferrer' }, 'Ouvrir Twitch et approuver') : '', ' avec ce code :'), el('p', { className: 'code' }, moi.code),
      el('p', { className: 'soft' }, 'N’approuvez que si ce code est le même sur Twitch. Cette page continue toute seule ensuite.'));
  }
  // un champ qu'on est en train d'écrire n'est pas remplacé
  if ($('mineList').contains(document.activeElement) && document.activeElement.tagName === 'INPUT') return;
  $('mineList').replaceChildren(...(moi.mine || []).map(a => {
    const ou = a.playing ? 'on l’entend en ce moment' : a.ahead === 0 ? 'le prochain' : a.ahead > 0 ? `${a.ahead} avant lui` : a.plays ? `joué ${a.plays} fois` : 'pas encore joué';
    const b = el('button', { type: 'button' }, 'Supprimer');
    // deux clics : le premier demande confirmation
    b.onclick = essayer(async () => {
      if (b.textContent !== 'Vraiment ?') { b.textContent = 'Vraiment ?'; setTimeout(() => { b.textContent = 'Supprimer'; }, 4000); return; }
      moi = await api('remove', { id: a.id });
      montrerCompte();
      await lireMorceaux();
    });
    const mots = el('input', { type: 'text', maxLength: 300, value: a.keywords.join(', '), placeholder: 'mots clés', ariaLabel: 'Mots clés : ' + a.title, autocomplete: 'off' });
    const garde = el('button', { type: 'button' }, 'Garder');
    garde.onclick = essayer(async () => { moi = await api('keywords', { id: a.id, keywords: mots.value }); montrerCompte(); await lireMorceaux(); dire('Mots clés gardés.'); });
    mots.onkeydown = e => { if (e.key === 'Enter') { mots.blur(); garde.click(); } };
    return el('li', {}, el('span', {}, a.title, el('br'), el('span', { className: 'soft' }, ou), el('span', { className: 'words' }, mots, garde)), b);
  }));
}

// ---- 4. les arrangements à télécharger
function montrerFichiers(lu) {
  const avant = JSON.stringify(fichiers);
  fichiers = lu;
  $('willBeShared').hidden = !lu.on;
  $('get').hidden = !lu.items.length;
  // pendant qu'on en reçoit un, son bouton reste en place
  if (recoit || JSON.stringify(lu) === avant) return;
  $('getList').replaceChildren(...lu.items.map(f => {
    const mo = (f.size / 1e6).toLocaleString('fr-FR', { maximumFractionDigits: 1 }), fin = new Date(f.until).toLocaleDateString('fr-FR', { day: 'numeric', month: 'long' });
    const b = el('button', { type: 'button', ariaLabel: `Télécharger ${f.title}, version de ${f.authors.join(', ')}` }, 'Télécharger');
    b.onclick = essayer(() => recevoir(f, b));
    return el('li', {}, el('span', {}, f.title, el('br'), el('span', { className: 'soft' }, `${f.composer} · version de ${f.authors.join(', ')} (n° ${f.id}) · ${mo} Mo · jusqu’au ${fin}`)), b);
  }));
}

async function recevoir(f, b) {
  if (!moi.login) { if (!moi.code) await connecter(); dire('Connectez-vous avec Twitch, puis téléchargez.'); $('login').scrollIntoView({ behavior: 'smooth' }); return; }
  if (recoit) return;
  recoit = true;
  b.disabled = true;
  b.textContent = 'En cours…';
  try {
    const r = await fetch('api/download?id=' + f.id);
    if (!r.ok) throw new Error((await r.json().catch(() => ({}))).error || 'Le serveur ne répond pas.');
    // le nom choisi par le serveur
    const nom = /filename\*=UTF-8''([^;]+)/.exec(r.headers.get('Content-Disposition') || '');
    const url = URL.createObjectURL(await r.blob());
    el('a', { href: url, download: nom ? decodeURIComponent(nom[1]) : `arrangement ${f.id}.mp3` }).click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } finally { recoit = false; b.disabled = false; b.textContent = 'Télécharger'; }
}

async function connecter() { moi = { login: '', ...await api('login', {}) }; montrerCompte(); clearTimeout(attente); attente = setTimeout(relire, 3000); }

// Une seule lecture à la fois. `revenu` : on revient sur la page, peut-être connecté entre-temps (approuvé sur Twitch, ou dans un autre onglet).
let enCours = false;
async function relire(revenu) {
  if (enCours) return;
  enCours = true;
  clearTimeout(attente);
  let encore = 15000;
  try {
    const avant = JSON.stringify(moi), attendait = !!moi.code;
    if (moi.login || moi.code || !relire.lu || revenu === true) moi = await api('me');
    relire.lu = true;
    if (attendait && moi.login) dire('Connecté : bonjour ' + moi.login + ' !');
    if (moi.error) dire(moi.error, true);
    if (moi.code) encore = 3000;
    // un clic en cours sur « Vraiment ? » n'est pas effacé pour rien
    if (JSON.stringify(moi) !== avant) montrerCompte();
    montrerFichiers(await api('downloads'));
    const n = await api('now');
    $('now').textContent = n.playing ? `En ce moment : ${n.title} — ${n.composer}` + (n.authors.length ? `, version de ${n.authors.join(', ')}` : '') : 'La musique est arrêtée.';
  } catch (e) { $('now').textContent = e.message; }
  enCours = false;
  // pendant la connexion, l'onglet est caché par celui de Twitch : on ne ralentit pas
  attente = setTimeout(relire, document.hidden && !moi.code ? 60000 : encore);
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) relire(true); });
window.addEventListener('focus', () => relire(true));

async function lireMorceaux() { morceaux = await api('works'); montrerMorceaux(); }

$('search').oninput = montrerMorceaux;
$('keywords').oninput = () => { brouillon.keywords = $('keywords').value; garder(); };
$('change').onclick = () => { $('edit').hidden = true; $('choose').hidden = false; etape(0); $('search').focus(); };
$('from').onchange = essayer(() => ouvrir(brouillon.movement, +$('from').value, true));
$('reset').onclick = essayer(() => ouvrir(brouillon.movement, brouillon.from, true));
$('send').onclick = essayer(async () => {
  if (!moi.login) { if (!moi.code) await connecter(); dire('Connectez-vous avec Twitch, puis envoyez : votre travail est gardé.'); $('login').scrollIntoView({ behavior: 'smooth' }); return; }
  $('send').disabled = true;
  try {
    const r = await api('submit', brouillon);
    dire(r.replaced ? 'Il remplace celui qui attendait.' : r.ahead ? `Envoyé ! ${r.ahead} avant le vôtre.` : 'Envoyé ! C’est le prochain morceau.');
    moi = await api('me');
    montrerCompte();
    await lireMorceaux();
  } finally { resumer(); }
});

essayer(async () => {
  relire();
  montrerCompte();
  etape(0);
  await lireMorceaux();
  if (brouillon.movement && morceaux.some(m => m.movement === brouillon.movement)) {
    try { await ouvrir(brouillon.movement, brouillon.from, false); }
    catch { await ouvrir(brouillon.movement, 0, true); }   // la version de départ a disparu
  }
})();
