// Ce que les pages des spectateurs ont en commun : lire le serveur, et voir qu'il a changé.
const $ = id => document.getElementById(id);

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
