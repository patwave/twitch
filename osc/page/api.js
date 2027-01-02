// Ce que les pages des spectateurs ont en commun : lire le serveur, et voir qu'il a changé.
const $ = id => document.getElementById(id);
// Tout texte venu du serveur passe par textContent, jamais par du HTML.
const el = (tag, props = {}, ...enfants) => { const e = Object.assign(document.createElement(tag), props); e.append(...enfants); return e; };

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
