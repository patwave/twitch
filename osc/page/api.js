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

async function api(chemin, corps) {
  const r = await fetch('api/' + chemin, corps === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(corps) });
  verifierVersion(r);
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || 'Le serveur ne répond pas.');
  return j;
}
