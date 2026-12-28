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
  'flute': 'Flûte', 'oboe': 'Hautbois', 'clarinet': 'Clarinette', 'bassoon': 'Basson', 'french-horn': 'Cor', 'trumpet': 'Trompette', 'timpani': 'Timbales',
};
const MOTS = { vibraphone: 'Vibraphone', 'vibraphone-no-trem': 'Vibraphone sans trémolo', 'bowed-glass': 'Verre frotté', 'bright-saw-stack': 'Synthé brillant', 'mystery-pad': 'Nappe mystérieuse', fiddle: 'Violon folk', 'slow-strings': 'Cordes très lentes' };
const FAMILLES = { keyboards: 'Claviers', mallets: 'Lames', strings: 'Cordes', winds: 'Vents', percussion: 'Percussions', voices: 'Voix', synths: 'Synthés', effects: 'Effets' };
const nomSon = s => {
  if (NOMS[s] !== undefined) return NOMS[s];
  const court = s.replace(/^(fluidr3-gm|generaluser-gs)-([\d]+-)*/, '');
  return MOTS[court] || court.replace(/-/g, ' ');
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
const sansAccent = s => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

// ---- 1. le morceau
const montrerArbre = pieceTree($('works'), 'folders');
function montrerMorceaux() {
  const mots = sansAccent($('search').value).split(/\s+/).filter(Boolean);
  const bouton = (m, petit, version) => ({ composer: m.composer, group: m.group, current: false, line: () => {
    const b = el('button', { type: 'button', title: m.title }, m.short, ...(petit ? [el('small', {}, petit)] : []));
    b.onclick = essayer(() => ouvrir(m.movement, version, true));
    return el('li', {}, b);
  } });
  const lignes = [];
  for (const m of morceaux) {
    const n = m.versions.length, nom = sansAccent(m.composer + ' ' + m.title);
    if (mots.every(w => nom.includes(w))) { lignes.push(bouton(m, n ? `${n} arrangement${n > 1 ? 's' : ''}` : '', 0)); continue; }
    // sinon par ses arrangements : leurs auteurs, leurs mots clés ; un clic part de cette version
    for (const a of m.versions) {
      const t = nom + ' ' + sansAccent([...a.authors, ...a.keywords].join(' '));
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
      if (x.mix.level || x.mix.reverb || x.mix.pan) brouillon.mix[x.voice] = { ...x.mix };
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
const change = x => (brouillon.sounds[x.voice] || '') !== x.chosen || JSON.stringify(brouillon.mix[x.voice] || NEUTRE) !== JSON.stringify({ level: x.mix.level, reverb: x.mix.reverb, pan: x.mix.pan });

function montrerVoix() {
  $('voices').replaceChildren(...voix.voices.map(x => {
    const bloc = el('div', { className: 'voice' }), titre = el('h3', {}, x.name), alerte = el('p', { className: 'warn', hidden: true });
    const choix = el('select', { ariaLabel: 'Instrument : ' + x.name });
    choix.append(new Option(`${nomSon(x.original) || 'Son'} (d’origine)`, ''));
    for (const [f, nom] of Object.entries(FAMILLES)) {
      const g = el('optgroup', { label: nom });
      for (const s of voix.sounds) if (s.family === f && s.sound !== x.original && (nomSon(s.sound) || s.sound === brouillon.sounds[x.voice])) g.append(new Option(nomSon(s.sound) || s.sound, s.sound));
      if (g.children.length) choix.append(g);
    }
    choix.value = brouillon.sounds[x.voice] || '';
    const verifier = () => {
      const s = voix.sounds.find(s => s.sound === choix.value);
      alerte.hidden = !s || s.lowest < 0 || x.lowest < 0 || (s.lowest <= x.lowest && s.highest >= x.highest);
      alerte.textContent = alerte.hidden ? '' : 'Certaines notes sont hors de portée de cet instrument : on ne les entendra pas.';
      bloc.classList.toggle('changed', change(x));
      resumer();
    };
    choix.onchange = () => { if (choix.value) brouillon.sounds[x.voice] = choix.value; else delete brouillon.sounds[x.voice]; garder(); verifier(); };
    const curseur = (cle, nom, min, max, dit) => {
      const o = el('output'), r = el('input', { type: 'range', min, max, step: 1 });
      r.value = (brouillon.mix[x.voice] || NEUTRE)[cle];
      o.textContent = dit(+r.value);
      r.oninput = () => {
        const d = { ...NEUTRE, ...brouillon.mix[x.voice], [cle]: +r.value };
        if (d.level || d.reverb || d.pan) brouillon.mix[x.voice] = d; else delete brouillon.mix[x.voice];
        o.textContent = dit(+r.value);
        garder(); verifier();
      };
      return el('label', {}, nom, o, r);
    };
    const signe = n => (n > 0 ? '+' : '') + n;
    bloc.append(titre, choix, alerte, el('div', { className: 'sliders' },
      curseur('level', 'Volume', -12, 6, n => signe(n) + ' dB'),
      curseur('reverb', 'Réverbération', -127, 127, n => n ? signe(Math.round(n / 1.27)) + ' %' : 'normale'),
      curseur('pan', 'Place', -100, 100, n => !n ? 'normale' : (n < 0 ? 'vers la gauche ' : 'vers la droite ') + Math.abs(n))));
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
$('change').onclick = () => { $('edit').hidden = true; $('choose').hidden = false; $('search').focus(); };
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
  await lireMorceaux();
  if (brouillon.movement && morceaux.some(m => m.movement === brouillon.movement)) {
    try { await ouvrir(brouillon.movement, brouillon.from, false); }
    catch { await ouvrir(brouillon.movement, 0, true); }   // la version de départ a disparu
  }
})();
