'use strict';
// L'atelier : le brouillon reste dans ce navigateur (localStorage) ; le serveur ne le reçoit qu'à l'envoi.
// Tout texte venu du serveur passe par textContent, jamais par du HTML.
const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...enfants) => { const e = Object.assign(document.createElement(tag), props); e.append(...enfants); return e; };
const NEUTRE = { level: 0, reverb: 0, pan: 0, echo: 0, echoType: null, echoTime: null, echoFeedback: null, echoMix: null };

// Noms français des sons du catalogue. '' : variante d'un autre son, pas proposée.
const NOMS = {
  'solo-violin': 'Violon solo', 'solo-violin-vsco': 'Violon solo, vibré', 'solo-violin-vsco-natural': 'Violon solo, naturel', 'solo-violin-vsco-bow': '', 'solo-violin-vsco-bow-2': '', 'solo-violin-vsco-bow-3': '', 'solo-violin-vsco-tuned': '',
  'solo-viola': 'Alto solo', 'solo-cello': 'Violoncelle solo', 'double-bass': 'Contrebasse solo', 'strings': 'Orchestre à cordes', 'slow-strings': 'Cordes lentes', 'pizzicato-strings': 'Cordes pincées', 'tremolo-strings': 'Cordes en trémolo',
  'violin-section': 'Violons', 'viola-section': 'Altos', 'cello-section': 'Violoncelles', 'contrabass': 'Contrebasses', 'violin-section-pizz': 'Violons pincés',
  'violin-section-stroke': 'Violons, archet court', 'violin-section-stroke-2': '', 'viola-section-stroke': 'Altos, archet court', 'cello-section-stroke': 'Violoncelles, archet court',
  'harpsichord': 'Clavecin', 'organ': 'Orgue', 'piano': 'Piano', 'grand-piano': 'Piano à queue', 'ravel': 'Piano de concert',
  'moog-bass': 'Moog basse', 'moog-lead': 'Moog solo', 'moog-soft': 'Moog doux', 'wurlitzer': 'Wurlitzer',
  'flute': 'Flûte', 'oboe': 'Hautbois', 'clarinet': 'Clarinette', 'bassoon': 'Basson', 'french-horn': 'Cor', 'trumpet': 'Trompette', 'timpani': 'Timbales',
};
const MOTS = { vibraphone: 'Vibraphone', 'vibraphone-no-trem': 'Vibraphone sans trémolo', 'bowed-glass': 'Verre frotté', 'bright-saw-stack': 'Synthé brillant', 'mystery-pad': 'Nappe mystérieuse', fiddle: 'Violon folk', 'slow-strings': 'Cordes très lentes' };
const FAMILLES = { keyboards: 'Claviers', mallets: 'Lames', strings: 'Cordes', winds: 'Vents', percussion: 'Percussions', voices: 'Voix', synths: 'Synthés', effects: 'Effets' };
// Catégories des synthés (« Moog · bass ») ; un son de synthé garde le nom de son auteur.
const CATEGORIES = { bass: 'basses', lead: 'solos', pads: 'nappes', strings: 'cordes', brass: 'cuivres', woodwind: 'bois', keys: 'claviers', bells: 'cloches', arpeggios: 'arpèges', drums: 'batterie', effects: 'effets', pianos: 'pianos', 'old pianos': 'pianos anciens', plucked: 'cordes pincées', struck: 'cordes frappées' };
const GROUPES = { Organ: 'Orgue', Ensemble: 'Cordes électroniques', Keys: 'Claviers à cordes', Analog: 'Analogique' };
const nomGroupe = g => { const nom = g.split(' · ')[0]; return GROUPES[nom] || nom; };
const nomCategorie = g => { const c = g.split(' · ')[1]; return c ? CATEGORIES[c] || c : ''; };
const nomSon = s => {
  if (NOMS[s] !== undefined) return NOMS[s];
  const court = s.replace(/^(fluidr3-gm|generaluser-gs)-([\d]+-)*/, '');
  return MOTS[court] || court.replace(/-/g, ' ');
};

// Son d'un synthé, en écarts autour du son choisi (bank/SynthTone.fs). dynamics se règle au dock seulement : celui de la version de départ reste.
const SON_NEUTRE = { brightness: 0, attack: 0, length: 0, dynamics: 50, glide: 0, lfoTarget: 'pitch', lfoRate: 75, lfoDepth: 0, lfoRamp: 40, movement: 0, tremolo: 0, speaker: 0, amp: 0, correction: 0, knobs: {} };
const ecart = (moins, plus) => n => !n ? 'normale' : `${n < 0 ? moins : plus} ${Math.abs(n)}`;
// correction se règle au dock seulement, comme dynamics.
const REGLAGES_WURLITZER = [
  ['tremolo', 'Trémolo', 0, n => n ? n + ' %' : 'aucun', 'Le balancement du vrai Wurlitzer, toujours à la même vitesse'],
  ['speaker', 'Haut-parleur', -100, n => !n ? 'normal' : n < 0 ? 'plus direct ' + -n : 'plus chaud ' + n, 'Un son direct, ou celui de ses petits haut-parleurs'],
  ['amp', 'Ampli', -100, n => !n ? 'normal' : n < 0 ? 'plus doux ' + -n : 'plus poussé ' + n, 'Son propre bouton de volume : poussé, les notes fortes saturent'],
];
// Les synthés décrits par des données (bank/synths.toml) : le serveur donne leur fiche, leurs réglages, gardés dans « knobs », et le nom de leurs sons.
const ditBouton = k => n => k.pickFr.length ? (n ? k.pickFr[n - 1] : k.zeroFr) : !n ? k.zeroFr || (k.min < 0 ? 'normale' : 'aucun')
  : k.min < 0 ? `${n < 0 ? k.lessFr || 'moins' : k.moreFr || 'plus'} ${Math.abs(n)}` : k.moreFr ? `${k.moreFr} à ${n} %` : n + ' %';
function decrire(synths) {
  for (const s of synths || []) {
    Object.assign(NOMS, s.soundsFr);
    SYNTHES[s.id] ??= { image: s.image, width: s.width, height: s.height, nom: s.nameFr, dit: s.saidFr, lien: s.link, logiciel: s.software,
      reglages: s.knobs.map(k => [k.key, k.nameFr, k.min, ditBouton(k), k.titleFr, k.max, k.pickFr.length > 0, k.group]) };
  }
}
const REGLAGES = [
  ['brightness', 'Brillance', -100, ecart('sombre', 'brillante')],
  ['attack', 'Attaque', -100, ecart('nette', 'douce')],
  ['length', 'Durée', -100, ecart('courte', 'longue')],
  ['glide', 'Glissé', -100, n => n === -100 ? 'aucun' : !n ? 'normal' : ecart('moins', 'plus')(n)],
  ['movement', 'Mouvement', 0, n => n ? n + ' %' : 'aucun', 'Les notes longues s’ouvrent, puis se referment, comme un souffle'],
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
  if (tone) tone.knobs = Object.fromEntries(Object.entries(tone.knobs || {}).filter(([, n]) => n).sort(([a], [b]) => a < b ? -1 : 1));
  if (tone && JSON.stringify(tone) === JSON.stringify(SON_NEUTRE)) tone = null;
  const p = { level: m.level || 0, reverb: m.reverb || 0, pan: m.pan || 0, echo: m.echo || 0, echoType: m.echoType ?? null, echoTime: m.echoTime ?? null, echoFeedback: m.echoFeedback ?? null, echoMix: m.echoMix ?? null, tone };
  return p.level || p.reverb || p.pan || p.echo || p.echoType !== null || p.echoTime !== null || p.echoFeedback !== null || p.echoMix !== null || tone ? p : null;
};

let fichiers = null, recoit = false;
let morceaux = [], voix = null, moi = { login: '' }, attente = 0;
let brouillon = { movement: '', from: 0, replace: false, sounds: {}, mix: {}, speed: 100, keywords: '' };
try { const lu = JSON.parse(localStorage.getItem('draft')); if (lu && typeof lu.movement === 'string') brouillon = { ...brouillon, ...lu }; } catch { /* rien de gardé */ }
const garder = () => { try { localStorage.setItem('draft', JSON.stringify(brouillon)); } catch { /* navigation privée */ } };

// L'atelier a été mis à jour pendant que la page était ouverte : ses boutons peuvent ne plus faire ce qu'ils disent. On propose de recharger ;
// le brouillon est gardé (localStorage).
let versionPage = null;
function verifierVersion(r) {
  const v = r.headers.get('X-Page');
  if (!v) return;
  versionPage ??= v;
  if (v !== versionPage) $('updated').hidden = false;
}

async function api(chemin, corps) {
  const r = await fetch('api/' + chemin, corps === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(corps) });
  verifierVersion(r);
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

// `replace` : ouvert par « Modifier », l'envoi remplacera cette version.
async function ouvrir(movement, from, neuf, replace = false) {
  dire('');
  const v = await api(`voices?movement=${encodeURIComponent(movement)}&from=${from}`);
  decrire(v.synths);
  voix = v;
  if (neuf) {
    // on part des sons et du mixage de la version choisie
    brouillon = { movement, from, replace, sounds: {}, mix: {}, speed: v.speed, keywords: brouillon.movement === movement ? brouillon.keywords : '' };
    for (const x of v.voices) {
      if (x.chosen) brouillon.sounds[x.voice] = x.chosen;
      const m = propre(x.mix);
      if (m) brouillon.mix[x.voice] = m;
    }
    brouillon.together = undefined;
  }
  brouillon.together ??= !!pareilles(handsOf(v.voices), brouillon.sounds, brouillon.mix);
  garder();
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
const mainsDuBloc = x => x.hands || [x];   // les mains réunies et leurs blocs : handsOf, voiceBlocks… (tree.js)
const pareilles = (mains, sons, mix) => sameHands(mains, x => [sons[x.voice] || x.original, propre(mix[x.voice]), sons[x.voice] ? null : x.tone]);
// Le bouton qui sépare ou réunit les mains, dans le titre de leur bloc.
const boutonMains = (texte, action) => {
  const b = el('button', { type: 'button', className: 'hands' }, texte);
  b.onclick = essayer(() => { if (action() !== false) (document.querySelector((direct.id ? '#liveVoices' : '#voices') + ' .hands') || document.body).focus(); });
  return b;
};

const change = x => mainsDuBloc(x).some(h => (brouillon.sounds[h.voice] || '') !== h.chosen || JSON.stringify(propre(brouillon.mix[h.voice])) !== JSON.stringify(propre(h.mix)));
const synthe = x => (voix.sounds.find(s => s.sound === (brouillon.sounds[x.voice] || x.original)) || {}).synth || '';
// Un établi : ce qu'on règle (sounds, mix, speed) et ce qu'on fait à chaque changement. L'atelier règle le brouillon ; le direct, ce qui joue.
const atelier = { get reglages() { return brouillon; }, voix: () => voix.voices, garder: () => garder(), deplies: new Set() };   // deplies : voix dont le volet du synthé est ouvert
// Change le mixage d'une voix.
const regler = (etabli, x, quoi) => {
  const mix = etabli.reglages.mix, m = propre({ ...NEUTRE, ...mix[x.voice], ...quoi });
  for (const h of mainsDuBloc(x)) if (m) mix[h.voice] = m; else delete mix[h.voice];
  etabli.garder();
};
// Remplit le rail d'un curseur entre sa valeur d'origine (0, ou data-zero) et son réglage.
const remplir = r => {
  const place = n => 100 * (n - r.min) / (r.max - r.min), a = place(+(r.dataset.zero ?? Math.max(0, +r.min))), b = place(+r.value);
  r.style.setProperty('--a', Math.min(a, b) + '%'); r.style.setProperty('--b', Math.max(a, b) + '%');
};
// Où l'on en est : 0 le morceau, 1 les instruments, 2 l'envoi.
const etape = n => [...$('steps').children].forEach((li, i) => {
  li.className = i < n ? 'done' : i === n ? 'now' : '';
  if (i === n) li.setAttribute('aria-current', 'step'); else li.removeAttribute('aria-current');
});
// Un curseur et sa valeur écrite.
const curseur = (nom, min, max, valeur, dit, change, zero) => {
  const o = el('output', {}, dit(valeur)), r = el('input', { type: 'range', min, max, step: 1 });
  if (zero !== undefined) r.dataset.zero = zero;
  r.value = valeur;
  remplir(r);
  r.oninput = () => { remplir(r); o.textContent = dit(+r.value); change(+r.value); };
  return el('label', {}, nom, o, r);
};
// Un bouton rotatif (Knob, dans knob.js) : pour ce qui se règle voix par voix.
const molette = (nom, min, max, valeur, dit, change, { aide = '', crans = false } = {}) => {
  const b = new Knob({ name: nom, title: aide, min, max, value: valeur, text: dit, steps: crans });
  b.input.addEventListener('input', () => change(+b.input.value));
  return b.element;
};
const signe = n => (n > 0 ? '+' : '') + n;
const curseurTempo = (etabli, ensuite) => curseur('Tempo', 50, 150, etabli.reglages.speed, n => n === 100 ? 'normal' : n + ' %', n => { etabli.reglages.speed = n; etabli.garder(); ensuite(); }, 100);
// Toute la réverbération ensemble : le curseur montre la moyenne des voix et les déplace d'autant, sans changer leurs écarts. `liste` : où sont leurs curseurs,
// que `redessiner` refait.
function curseurReverb(etabli, voix, ensuite, liste, redessiner) {
  const de = x => (etabli.reglages.mix[x.voice] || NEUTRE).reverb, moyenne = () => Math.round(voix.reduce((somme, x) => somme + de(x), 0) / voix.length);
  let depart = null;   // les voix quand on a pris le curseur : au bout de la course, revenir en arrière rend les écarts
  const dit = n => n ? signe(Math.round(n / 1.27)) + ' %' : 'normale';
  const c = curseur('Réverbération de tout l’orchestre', -127, 127, moyenne(), dit, n => {
    const mix = etabli.reglages.mix;
    depart ??= { moyenne: moyenne(), voix: voix.map(de) };
    voix.forEach((x, i) => {
      const m = propre({ ...NEUTRE, ...mix[x.voice], reverb: Math.max(-127, Math.min(127, depart.voix[i] + n - depart.moyenne)) });
      if (m) mix[x.voice] = m; else delete mix[x.voice];
    });
    etabli.garder(); ensuite();
  });
  const r = c.querySelector('input');
  r.onchange = () => { depart = null; redessiner(); };
  liste.onchange = () => { r.value = moyenne(); remplir(r); c.querySelector('output').textContent = dit(+r.value); };   // une voix réglée seule déplace la moyenne
  return c;
}
// Un seul écho par morceau : ses réglages sont ceux des voix qui en ont ; sans aucune, ceux qu'on a choisis attendent la première.
const ECHOS = ['Numérique : net, de gauche à droite', 'Analogique : plus sombre à chaque retour', 'À bande : chaud, un peu flottant, comme un Echoplex'];
const DUREES_ECHO = [['1/32', 'triple croche'], ['1/16t', 'double croche de triolet'], ['1/16', 'double croche'], ['1/16d', 'double croche pointée'], ['1/8t', 'croche de triolet'], ['1/8', 'croche'],
  ['1/8d', 'croche pointée'], ['1/4t', 'noire de triolet'], ['1/4', 'noire'], ['1/4d', 'noire pointée'], ['1/2', 'blanche']];
const ECHO_NEUTRE = { echoType: 0, echoTime: '1/8d', echoFeedback: 50, echoMix: 70 };
const echoDe = (etabli, x) => (x.echo || 0) + (etabli.reglages.mix[x.voice] || NEUTRE).echo;
function echoActuel(etabli) {
  const x = etabli.voix().find(x => echoDe(etabli, x) > 0), m = x && (etabli.reglages.mix[x.voice] || NEUTRE);
  return x ? Object.fromEntries(Object.entries(ECHO_NEUTRE).map(([cle, defaut]) => [cle, m[cle] ?? x[cle] ?? defaut])) : { ...ECHO_NEUTRE, ...etabli.echoVoulu };
}
function choixEcho(etabli, ensuite) {
  const mettre = quoi => {
    etabli.echoVoulu = { ...echoActuel(etabli), ...quoi };
    for (const x of etabli.voix()) if (echoDe(etabli, x) > 0) regler(etabli, x, quoi);
    ensuite();
  };
  const { echoType, echoTime, echoFeedback, echoMix } = echoActuel(etabli), libre = !DUREES_ECHO.some(([d]) => d === echoTime);
  const type = el('select', {}, ...ECHOS.map((nom, i) => el('option', { value: i }, nom)));
  type.value = echoType;
  type.onchange = () => mettre({ echoType: +type.value });
  const ms = curseur('Durée de l’écho', 30, 3000, libre ? +echoTime : 350, n => n + ' ms', n => mettre({ echoTime: String(n) }), 30);
  const duree = el('select', {}, ...DUREES_ECHO.map(([d, nom]) => el('option', { value: d }, 'En rythme : ' + nom)), el('option', { value: 'ms' }, 'Libre, en millisecondes'));
  duree.value = libre ? 'ms' : echoTime;
  ms.hidden = !libre;
  duree.onchange = () => { ms.hidden = duree.value !== 'ms'; mettre({ echoTime: ms.hidden ? duree.value : ms.querySelector('input').value }); };
  return [el('label', {}, 'Type d’écho', type), el('label', {}, 'Rythme de l’écho', duree), ms,
    curseur('Répétitions de l’écho (feedback)', 0, 90, echoFeedback, n => n ? n + ' %' : 'une seule', n => mettre({ echoFeedback: n })),
    curseur('Niveau de l’écho (mix)', 0, 100, echoMix, n => n + ' %', n => mettre({ echoMix: n }))];
}
const curseursMixage = (etabli, x, ensuite) => el('div', { className: 'knobs' }, ...[
  ['level', 'Volume', -12, 6, n => signe(n) + ' dB'],
  ['reverb', 'Réverbération', -127, 127, n => n ? signe(Math.round(n / 1.27)) + ' %' : 'normale'],
  ['pan', 'Place', -100, 100, n => !n ? 'normale' : (n < 0 ? 'gauche ' : 'droite ') + Math.abs(n)],
  ['echo', 'Écho', -(x.echo || 0), 100 - (x.echo || 0), n => n + (x.echo || 0) ? n + (x.echo || 0) + ' %' : 'aucun'],
].map(([cle, nom, min, max, dit]) => molette(nom, min, max, (etabli.reglages.mix[x.voice] || NEUTRE)[cle], dit, n => { regler(etabli, x, cle === 'echo' ? { ...echoActuel(etabli), echo: n } : { [cle]: n }); ensuite(); })));

// Un synthé tel que la page le présente.
const SYNTHES = {
  moog: { image: 'moog.webp', width: 880, height: 428, nom: 'Minimoog', dit: 'Synthétiseur des années 70', lien: 'https://github.com/idlefoundry/ca-72', logiciel: 'CA-72' },
  wurlitzer: { image: 'wurlitzer.webp', width: 880, height: 313, nom: 'Wurlitzer 200A', dit: 'Piano électrique des années 70', lien: 'https://github.com/hal0zer0/openwurli', logiciel: 'OpenWurli' },
};
// Le volet des réglages d'un synthé (modele : une clé de SYNTHES ; '' : pas de volet), réécrit quand un choix en montre ou en cache d'autres.
function voletSon(etabli, x, volet, change, modele) {
  volet.hidden = !modele;
  if (!modele) { volet.replaceChildren(); return; }
  const s = SYNTHES[modele];
  const regle = () => (etabli.reglages.mix[x.voice] || {}).tone, gardes = () => (etabli.reglages.sounds || {})[x.voice] ? null : x.tone,   // ceux du morceau, pour son propre son
    son = () => ({ ...SON_NEUTRE, ...(regle() || gardes()) });
  const mettre = quoi => { regler(etabli, x, { tone: { ...son(), ...quoi } }); change(); origine.hidden = !regle(); };
  const bouton = ([cle, nom, min, dit, aide, max, crans], ensuite) => {
    const valeur = s.reglages ? (son().knobs || {})[cle] || 0 : son()[cle];
    return molette(nom, min, max ?? 100, valeur, dit, n => { mettre(s.reglages ? { knobs: { ...son().knobs, [cle]: n } } : { [cle]: n }); if (ensuite) ensuite(); }, { aide, crans });
  };
  const tous = s.reglages || { wurlitzer: REGLAGES_WURLITZER }[modele] || REGLAGES, enveloppe = tous.filter(k => k[7] === 'envelope');
  const origine = el('button', { type: 'button', hidden: !regle() }, 'Son d’origine');
  origine.onclick = () => { regler(etabli, x, { tone: null }); change(); voletSon(etabli, x, volet, change, modele); };
  const cible = el('select', {}, ...VIBRE.map(([v, nom]) => new Option(nom, v)));
  cible.value = son().lfoTarget;
  cible.onchange = () => mettre({ lfoTarget: cible.value });
  // sans vibration, seule sa force se montre
  const [force, ...suite] = VIBRATION.map(k => bouton(k, k[0] === 'lfoDepth' ? () => montrer() : null)), vibre = [...suite, el('label', {}, 'Ce qui vibre', cible)];
  const montrer = () => vibre.forEach(v => { v.hidden = !son().lfoDepth; });
  montrer();
  volet.open = etabli.deplies.has(x.voice);
  volet.ontoggle = () => etabli.deplies[volet.open ? 'add' : 'delete'](x.voice);
  volet.replaceChildren(
    el('summary', {}, ...(s.image ? [el('img', { src: s.image, width: s.width, height: s.height, alt: '' })] : []), el('span', {}, el('strong', {}, s.nom), el('span', { className: 'soft' }, s.dit))),
    el('div', { className: 'knobs' }, ...tous.filter(k => k[7] !== 'envelope').map(k => bouton(k))),
    ...(enveloppe.length ? [el('fieldset', {}, el('legend', {}, 'Enveloppe'), el('div', { className: 'knobs' }, ...enveloppe.map(k => bouton(k))))] : []),
    ...(modele === 'moog' ? [el('fieldset', {}, el('legend', {}, 'Vibration'), el('div', { className: 'knobs' }, force, ...vibre))] : []),
    el('div', { className: 'foot' }, el('p', { className: 'soft' }, 'Ici, un logiciel libre, ', el('a', { href: s.lien, target: '_blank', rel: 'noopener noreferrer' }, s.logiciel), ', imite son son.'), origine));
}

// Le même choix de son que dans le dock (soundPicker, dans tree.js), avec les mots de cette page.
const montrerSons = soundPicker({
  kind: k => k === 'Synths' ? 'Synthés' : 'Instruments', group: s => s.kind === 'Synths' ? nomGroupe(s.group) : FAMILLES[s.family] || s.family, sub: s => s.kind === 'Synths' ? nomCategorie(s.group) : '',
  name: s => nomSon(s.sound) || s.sound, original: 'd’origine', showOriginal: true, outOfRange: 'notes hors de portée', none: 'Aucun son trouvé.',
  find: 'Chercher un son : basse, flûte, cordes…', choose: 'Choisir un son', previous: 'Son précédent', next: 'Son suivant',
  oneNote: 'Pas de Moog ici : il ne joue qu’une note à la fois, et cette voix joue des accords.',
});

// La main gauche prend le son et les réglages de la droite.
function reunir(mains) {
  const [droite, ...autres] = mains, son = brouillon.sounds[droite.voice] || droite.original, mix = brouillon.mix[droite.voice];
  const s = voix.sounds.find(s => s.sound === son);
  if (s && s.mono && !mains.every(x => x.mono)) {
    dire(`${nomSon(son) || son} ne joue qu’une note à la fois : pour réunir les mains, choisissez d’abord un autre son à la main droite.`, true);
    return false;
  }
  const tone = (mix || {}).tone || (brouillon.sounds[droite.voice] ? null : droite.tone);
  for (const x of autres) {
    if (son === x.original) delete brouillon.sounds[x.voice]; else brouillon.sounds[x.voice] = son;
    const m = propre({ ...NEUTRE, ...mix, tone });
    if (m) brouillon.mix[x.voice] = m; else delete brouillon.mix[x.voice];
  }
}
function montrerVoix(seulement) {   // seulement : les voix, sans refaire les curseurs du haut
  const mains = handsOf(voix.voices);
  const basculer = ensemble => () => {
    if (ensemble && reunir(mains) === false) return false;
    brouillon.together = ensemble;
    garder();
    montrerVoix();
  };
  if (!seulement) $('tempo').replaceChildren(el('div', { className: 'sliders' }, curseurTempo(atelier, resumer), curseurReverb(atelier, voix.voices, resumer, $('voices'), () => montrerVoix(true)), ...choixEcho(atelier, resumer)));
  $('voices').replaceChildren(...voiceBlocks(voix.voices, brouillon.together).map(x => {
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
        for (const h of mainsDuBloc(x)) if (son === h.original) delete brouillon.sounds[h.voice]; else brouillon.sounds[h.voice] = son;
        regler(atelier, x, { tone: null });   // réglés pour un autre son
        choisir(); voletSon(atelier, x, volet, verifier, synthe(x)); verifier();
      } });
    choisir();
    voletSon(atelier, x, volet, verifier, synthe(x));
    const mixage = curseursMixage(atelier, x, verifier);
    const deux = x.hands ? [boutonMains('Séparer les mains', basculer(false))] : mains && x === mains[0] ? [boutonMains('Réunir les mains', basculer(true))] : [];
    bloc.append(el('header', {}, titre, ...deux), el('div', {}, el('div', { className: 'instrument' }, choix, volet, alerte), mixage));
    verifier();
    return bloc;
  }));
  resumer();
}

let rendu = false;   // un envoi est en route : pas de second clic
const peutPartir = a => !!a && a.ahead < 0 && !a.playing;

function resumer() {
  if (!voix) return;
  const v = voix.voices.filter(change).length, tempo = brouillon.speed !== voix.speed, n = v + tempo;
  $('summary').textContent = [v && `${v} voix changée${v > 1 ? 's' : ''}`, tempo && 'tempo changé'].filter(Boolean).join(', ') || 'Rien de changé pour l’instant';
  $('save').disabled = rendu || !n;
  // un de ses arrangements, déjà enregistré, s'envoie sans rien y changer (sauf s'il attend déjà)
  $('send').disabled = rendu || !n && !(brouillon.replace && peutPartir((moi.mine || []).find(a => a.id === brouillon.from)));
  $('edit').classList.toggle('ready', n > 0);
  if (!$('edit').hidden) etape(n ? 2 : 1);
}

// ---- régler son arrangement pendant qu'il passe
const direct = { id: 0, voices: [], voix: () => direct.voices, reglages: { mix: {}, speed: 100 }, sale: false, envoi: false, deplies: new Set(), garder() { direct.sale = true; envoyerDirect(); } };
// La dernière position des curseurs, dix fois par seconde au plus, une requête à la fois.
async function envoyerDirect() {
  if (direct.envoi) return;
  direct.envoi = true;
  const id = direct.id;
  try {
    while (direct.sale && direct.id === id) {
      direct.sale = false;
      const pause = new Promise(fini => setTimeout(fini, 100));
      moi.live = (await api('live', { id, ...direct.reglages })).live;
      montrerDirect();
      await pause;
    }
  } catch (e) { direct.sale = false; dire(e.message, true); relire(true); }
  direct.envoi = false;
  if (direct.sale) envoyerDirect();
}
function fermerDirect() { direct.id = 0; direct.sale = false; $('liveVoices').replaceChildren(); }
async function ouvrirDirect() {
  const l = moi.live, v = await api(`voices?movement=${encodeURIComponent(l.movement)}&from=${l.id}`);
  decrire(v.synths);
  const mix = {};
  for (const x of v.voices) { const m = propre(l.mix[x.voice]); if (m) mix[x.voice] = m; }
  Object.assign(direct, { id: l.id, voices: v.voices, reglages: { mix, speed: l.speed }, sale: false });
  // séparées à l'écran seulement ; un son ne se change pas en direct, donc on ne réunit que des mains pareilles
  const mains = handsOf(v.voices), sons = Object.fromEntries(v.voices.map(x => [x.voice, x.chosen]));
  montrerVoixDirect(v, mains, !!pareilles(mains, sons, mix));
  montrerDirect();
}
function montrerVoixDirect(v, mains, ensemble) {
  const rien = () => {}, memeSon = mains && new Set(mains.map(x => x.chosen || x.original)).size === 1;
  const basculer = oui => () => {
    if (oui) regler(direct, joinHands(mains), direct.reglages.mix[mains[0].voice] || NEUTRE);
    montrerVoixDirect(v, mains, oui);
  };
  const blocs = () => voiceBlocks(v.voices, ensemble).map(x => {
    const volet = el('details', { className: 'tone' }), son = v.sounds.find(s => s.sound === (x.chosen || x.original));
    voletSon(direct, x, volet, rien, (son || {}).synth);
    return el('div', { className: 'voice' }, el('header', {}, el('h3', {}, x.name), el('span', { className: 'soft' }, nomSon(x.chosen || x.original)),
      ...(x.hands ? [boutonMains('Séparer les mains', basculer(false))] : memeSon && x === mains[0] ? [boutonMains('Réunir les mains', basculer(true))] : [])), el('div', {}, curseursMixage(direct, x, rien), volet));
  });
  const liste = el('div', { className: 'voices' }, ...blocs());
  $('liveVoices').replaceChildren(el('div', { className: 'sliders' }, curseurTempo(direct, rien), curseurReverb(direct, v.voices, rien, liste, () => liste.replaceChildren(...blocs())), ...choixEcho(direct, rien)), liste);
}
function montrerDirect() {
  const l = moi.live, libre = !!l && l.playing && l.allowed && !l.taken;
  // plus rien à régler : les curseurs partent ; ce qui a été réglé attend une réponse
  if (direct.id && !(libre && l.id === direct.id)) fermerDirect();
  $('live').hidden = !l || !(libre || l.changed);
  document.querySelector('main').classList.toggle('tuning', !!direct.id);   // un seul établi à la fois : celui du brouillon se cache
  if ($('live').hidden) return;
  $('liveTitle').textContent = l.title;
  $('liveState').textContent = libre ? 'Votre arrangement passe en ce moment.' : 'Le réglage en direct est terminé. Gardez-vous ce que vous avez réglé ?';
  $('liveOpen').hidden = !libre;
  $('liveOpen').textContent = direct.id ? 'Fermer' : 'Régler en direct';
  $('liveOpen').classList.toggle('primary', !direct.id);
  $('liveDelay').hidden = !libre;
  $('liveVoices').hidden = !direct.id;
  $('liveEnd').hidden = !l.changed || !!direct.id;   // curseurs ouverts : « Fermer » le demandera
}
const partiDirect = async () => { while (direct.envoi || direct.sale) await new Promise(fini => setTimeout(fini, 50)); };   // le dernier réglage est arrivé
const finirDirect = async keep => {
  if (!keep) direct.sale = false;
  await partiDirect();
  const id = moi.live.id;
  moi = await api('live/end', { id, keep });
  fermerDirect();
  montrerCompte();
  // l'établi part de cet arrangement, sans rien de changé : il en montre les nouveaux réglages
  if (keep && voix && brouillon.from === id && $('save').disabled) await ouvrir(brouillon.movement, id, true, brouillon.replace);
  dire(keep ? 'Gardé : votre arrangement passera comme ça la prochaine fois.' : 'Votre arrangement est comme avant.');
};
// Ferme les curseurs ; s'ils ont changé quelque chose, demande d'abord quoi en faire. false : on continue à régler.
async function rangerDirect() {
  await partiDirect();
  moi = await api('me');
  if (moi.live && moi.live.changed) {
    const d = $('closing');
    d.returnValue = '';
    const choix = await new Promise(fini => { d.onclose = () => fini(d.returnValue); d.showModal(); });
    if (!choix) return false;
    await finirDirect(choix === 'keep');
  } else { fermerDirect(); montrerDirect(); }
  return true;
}
$('liveOpen').onclick = essayer(() => direct.id ? rangerDirect() : ouvrirDirect());
$('liveKeep').onclick = essayer(() => finirDirect(true));
$('liveBack').onclick = essayer(() => finirDirect(false));

// ---- 3. l'envoi, le compte
const quand = t => new Date(t).toLocaleString('fr-FR', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
function montrerCompte() {
  montrerDirect();
  resumer();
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
    // rouvre l'arrangement dans l'établi ; s'il y est déjà, le travail en cours reste
    const edite = el('button', { type: 'button', ariaLabel: 'Modifier : ' + a.title }, 'Modifier');
    edite.onclick = essayer(async () => {
      const la = voix && brouillon.replace && brouillon.from === a.id;
      if (voix && !la && !$('save').disabled && edite.textContent !== 'Perdre les changements en cours ?') {
        edite.textContent = 'Perdre les changements en cours ?'; setTimeout(() => { edite.textContent = 'Modifier'; }, 4000); return;
      }
      edite.textContent = 'Modifier';
      if (direct.id && !await rangerDirect()) return;
      if (la) { $('choose').hidden = true; $('edit').hidden = false; resumer(); }
      else {
        await ouvrir(a.movement, a.id, true, true);
        $('keywords').value = brouillon.keywords = a.keywords.join(', ');
        garder();
      }
      $('edit').scrollIntoView({ behavior: 'smooth' });
    });
    const envoie = el('button', { type: 'button', ariaLabel: 'Envoyer : ' + a.title }, 'Envoyer');
    envoie.onclick = essayer(async () => { envoie.disabled = true; try { dire(parti(await api('send', { id: a.id }))); } finally { moi = await api('me'); montrerCompte(); resumer(); } });
    const mots = el('input', { type: 'text', maxLength: 300, value: a.keywords.join(', '), placeholder: 'mots clés', ariaLabel: 'Mots clés : ' + a.title, autocomplete: 'off' });
    const garde = el('button', { type: 'button' }, 'Garder');
    garde.onclick = essayer(async () => { moi = await api('keywords', { id: a.id, keywords: mots.value }); montrerCompte(); await lireMorceaux(); dire('Mots clés gardés.'); });
    mots.onkeydown = e => { if (e.key === 'Enter') { mots.blur(); garde.click(); } };
    return el('li', {}, el('span', {}, a.title, el('br'), el('span', { className: 'soft' }, `n° ${a.id}, ${quand(a.created)}, ${ou}`), el('span', { className: 'words' }, mots, garde)), el('span', { className: 'actions' }, ...(peutPartir(a) ? [envoie] : []), edite, b));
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
    if (moi.code || moi.live) encore = 3000;   // un morceau qui passe finit bientôt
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
$('reset').onclick = essayer(() => ouvrir(brouillon.movement, brouillon.from, true, brouillon.replace));
const parti = r => r.replaced ? 'Envoyé ! Il passe à la place de celui qui attendait, resté dans « Mes arrangements ».' : r.ahead > 0 ? `Envoyé ! ${r.ahead} avant le vôtre.` : 'Envoyé ! C’est le prochain morceau.';
// save : seulement enregistré, sans file ni annonce. Ensuite, on continue sur la version enregistrée : la fois d'après la remplace.
const rendre = save => essayer(async () => {
  if (!moi.login) { if (!moi.code) await connecter(); dire(`Connectez-vous avec Twitch, puis ${save ? 'enregistrez' : 'envoyez'} : votre travail est gardé.`); $('login').scrollIntoView({ behavior: 'smooth' }); return; }
  const neuf = !$('save').disabled;   // sinon, rien de changé : l'arrangement part tel qu'il est enregistré
  rendu = true;
  resumer();
  try {
    const r = neuf ? await api('submit', { ...brouillon, save }) : await api('send', { id: brouillon.from });
    const mot = !save ? parti(r) : r.ahead < 0 ? 'Enregistré dans « Mes arrangements ». Rien n’est annoncé.' : 'Enregistré. Il garde sa place dans la file.';
    dire(mot);
    moi = await api('me');
    montrerCompte();
    await lireMorceaux();
    // l'ancien n'existe plus, ou la suite se fait sur la version enregistrée
    if (neuf && (save || brouillon.replace)) { const mots = brouillon.keywords; await ouvrir(brouillon.movement, r.id, true, true); $('keywords').value = brouillon.keywords = mots; garder(); dire(mot); }
  } finally { rendu = false; resumer(); }
});
$('save').onclick = rendre(true);
$('reload').onclick = () => { garder(); location.reload(); };
$('send').onclick = rendre(false);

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
