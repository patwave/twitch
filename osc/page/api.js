// Ce que les pages des spectateurs ont en commun : lire le serveur, et voir qu'il a changé.
const $ = id => document.getElementById(id);
// Tout texte venu du serveur passe par textContent, jamais par du HTML.
const el = (tag, props = {}, ...enfants) => { const e = Object.assign(document.createElement(tag), props); e.append(...enfants); return e; };

// Noms français des sons du catalogue. '' : variante d'un autre son, pas proposée.
const NOMS = {
  'solo-violin': 'Violon solo', 'solo-violin-vsco': 'Violon solo, vibré', 'solo-violin-vsco-natural': 'Violon solo, naturel', 'solo-violin-vsco-bow': '', 'solo-violin-vsco-bow-2': '', 'solo-violin-vsco-bow-3': '', 'solo-violin-vsco-tuned': '',
  'solo-viola': 'Alto solo', 'solo-cello': 'Violoncelle solo', 'double-bass': 'Contrebasse solo', 'strings': 'Orchestre à cordes', 'slow-strings': 'Cordes lentes', 'pizzicato-strings': 'Cordes pincées', 'tremolo-strings': 'Cordes en trémolo',
  'violin-section': 'Violons', 'viola-section': 'Altos', 'cello-section': 'Violoncelles', 'contrabass': 'Contrebasses', 'violin-section-pizz': 'Violons pincés',
  'violin-section-stroke': 'Violons, archet court', 'violin-section-stroke-2': '', 'viola-section-stroke': 'Altos, archet court', 'cello-section-stroke': 'Violoncelles, archet court',
  'harpsichord': 'Clavecin', 'organ': 'Orgue', 'piano': 'Piano', 'grand-piano': 'Piano à queue', 'ravel': 'Piano de concert',
  'moog-bass': 'Moog basse', 'moog-lead': 'Moog solo', 'moog-soft': 'Moog doux', 'wurlitzer': 'Wurlitzer',
  'flute': 'Flûte', 'oboe': 'Hautbois', 'clarinet': 'Clarinette', 'bassoon': 'Basson', 'french-horn': 'Cor', 'trumpet': 'Trompette', 'timpani': 'Timbales',
  'kit-round': 'Boîte à rythmes ronde', 'kit-house': 'Batterie house', 'kit-hip-hop': 'Batterie hip-hop', 'kit-chip': 'Batterie 8 bits', 'kit-studio': 'Batterie de studio', 'kit-jazz': 'Petite batterie jazz', 'kit-analog': 'Boîte à rythmes analogique',
};
const MOTS = { vibraphone: 'Vibraphone', 'vibraphone-no-trem': 'Vibraphone sans trémolo', 'bowed-glass': 'Verre frotté', 'bright-saw-stack': 'Synthé brillant', 'mystery-pad': 'Nappe mystérieuse', fiddle: 'Violon folk', 'slow-strings': 'Cordes très lentes' };
const nomSon = s => {
  if (NOMS[s] !== undefined) return NOMS[s];
  const court = s.replace(/^(fluidr3-gm|generaluser-gs)-([\d]+-)*/, '');
  return MOTS[court] || court.replace(/-/g, ' ');
};
/// Le nom à montrer pour un son déjà en place : une variante porte celui du son dont elle vient.
const nomMontre = s => nomSon(s) || nomSon(s.replace(/(-(bow|tuned|\d+))+$/, '')) || s;

let effacer = 0;
const dire = (texte, mal) => {
  $('message').textContent = texte;
  $('message').className = mal ? 'bad' : '';
  clearTimeout(effacer);
  // une erreur reste jusqu'au message suivant
  if (!mal) effacer = setTimeout(() => { $('message').textContent = ''; }, 8000);
};
const essayer = f => async (...a) => { try { await f(...a); } catch (e) { dire(e.message, true); } };

/// La connexion par code chez Twitch : l'adresse et le code, dans #loginCode.
function montrerCode({ code, url }) {
  // seule une adresse de Twitch est ouverte
  const sur = url.startsWith('https://www.twitch.tv/');
  $('loginCode').replaceChildren(el('p', {}, sur ? el('a', { href: url, target: '_blank', rel: 'noopener noreferrer' }, 'Ouvrir Twitch et approuver') : '', ' avec ce code :'), el('p', { className: 'code' }, code),
    el('p', { className: 'soft' }, 'N’approuvez que si ce code est le même sur Twitch. Cette page continue toute seule ensuite.'));
}

// Le site a été mis à jour pendant que la page était ouverte : ses boutons peuvent ne plus faire ce qu'ils disent. On propose de recharger.
let versionPage = null;
function verifierVersion(r) {
  const v = r.headers.get('X-Page');
  if (!v) return;
  versionPage ??= v;
  if (v !== versionPage) $('updated').hidden = false;
}

// Un redémarrage prévu : le serveur le dit dans ses réponses (X-Restart). Le bandeau reste pendant la coupure, jusqu'à ce qu'il réponde de nouveau ;
// au bout de deux minutes de silence, ce n'est plus une petite maintenance.
let relance = false, muetDepuis = 0;
function montrerRelance(texte) {
  const p = $('restarting').firstElementChild;
  if (p.textContent !== texte) p.textContent = texte;
  $('restarting').hidden = !texte;
}
function verifierRelance(r) {
  if (r) {
    muetDepuis = 0;
    relance = r.headers.has('X-Restart');
    montrerRelance(relance ? 'Petite maintenance à la fin de ce morceau : retour dans une vingtaine de secondes. Vos demandes sont gardées.' : '');
  } else if (relance) {
    muetDepuis ||= Date.now();
    relance = Date.now() - muetDepuis < 120000;
    montrerRelance(relance ? 'Petite maintenance en cours : retour dans une vingtaine de secondes. Vos demandes sont gardées.' : '');
  }
}
// ce qu'une lecture régulière montre quand elle échoue : rien, si le bandeau le dit déjà
const panne = e => relance ? '' : e.message;

async function api(chemin, corps) {
  const r = await fetch('api/' + chemin, corps === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(corps) }).catch(() => null);
  // sans X-Page, c'est Caddy qui répond à la place du serveur arrêté
  if (!r || !r.headers.has('X-Page')) {
    verifierRelance(null);
    throw new Error(relance ? 'Petite maintenance en cours, réessayez dans une vingtaine de secondes.' : 'Le serveur ne répond pas. La page réessaie toute seule.');
  }
  verifierRelance(r);
  verifierVersion(r);
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || 'Le serveur ne répond pas.');
  return j;
}
