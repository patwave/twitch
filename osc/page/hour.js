// L'heure qui vient (Schedule.fs) : le morceau en cours avec son curseur, ses passages et les changements prévus, puis les suivants. Chacun y
// ajoute, déplace ou enlève ses lignes ; les modérateurs touchent à tout. C'est le serveur qui décide : ici, on ne cache que les boutons inutiles.
const ligne = (tag, texte, classe) => el(tag, { textContent: texte || '', className: classe || '' });
const duree = s => { const t = Math.round(s); return `${Math.floor(t / 60)}:${String(t % 60).padStart(2, '0')}`; };
const heure = s => new Date(Date.now() + s * 1000).toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
const auteurs = p => p.credits.length ? `version de ${p.credits.join(', ')}` : '';

let lu = null, luA = 0, retard = null, vuMorceau = '', vuSuite = '', lignes = [];
let moi = { login: '', follower: false, chief: false }, connexion = null;

const ecrit = () => moi.follower || moi.chief;
const aMoi = par => moi.chief || (!!par && moi.login.toLowerCase() === par.toLowerCase());
const agir = (chemin, corps, dit) => essayer(async () => { await api('script/' + chemin, corps); if (dit) dire(dit); await lire(); });
const bouton = (texte, clic, nom) => { const b = el('button', { type: 'button', onclick: clic }, texte); if (nom) b.setAttribute('aria-label', `${texte} : ${nom}`); return b; };
/// Les boutons d'un changement prévu. `cible` : son morceau ("" : celui qu'on entend) et ses mesures.
function boutonsLigne(c, cible) {
  if (!ecrit() || !aMoi(c.by)) return '';
  const nom = `${c.label}, mesure ${c.bar}`;
  return el('div', { className: 'acts' }, bouton('Déplacer', () => prevoir(cible, c), nom), bouton('Enlever', agir('line/remove', { id: c.id }, 'Réglage enlevé.'), nom));
}

/// Ce que la version change d'elle-même (automation de l'atelier) : ses courbes, à l'échelle du morceau, et ses instruments. À lire seulement.
function deLaVersion(p, total) {
  const svg = (nom, a) => { const e = document.createElementNS('http://www.w3.org/2000/svg', nom); for (const [k, v] of Object.entries(a)) e.setAttribute(k, v); return e; };
  const X = s => s / (total || 1) * 1000, Y = h => 20 - Math.max(-1, Math.min(1, h)) * 17;
  const courbes = p.curves.map(c => {
    const s = svg('svg', { viewBox: '0 0 1000 40', preserveAspectRatio: 'none', 'aria-hidden': 'true' }), l = c.points;
    s.append(svg('line', { x1: 0, x2: 1000, y1: 20, y2: 20 }),
      svg('polyline', { points: [`0,${Y(l[0].at > 0 ? l[0].height : hauteur(l, 0))}`, ...l.filter(q => q.at >= 0).map(q => `${X(q.at)},${Y(q.height)}`), `1000,${Y(l[l.length - 1].height)}`].join(' ') }));
    return el('li', {}, ligne('span', c.name), s);
  });
  const sons = p.sounds.map(x => el('li', {}, ligne('span', `mesure ${x.bar}`, 'bar'), ligne('div', `${x.voice} : ${x.name || nomMontre(x.sound)}`)));
  return [courbes.length ? el('ul', { className: 'curves' }, ...courbes) : '', sons.length ? el('ol', { className: 'lines own' }, ...sons) : ''];
}
/// La hauteur d'une courbe à cet instant.
function hauteur(l, s) {
  const a = l.filter(q => q.at <= s).pop(), b = l.find(q => q.at > s);
  return !a ? b.height : !b ? a.height : a.height + (b.height - a.height) * (s - a.at) / (b.at - a.at);
}
const changeSeule = p => p.curves.length + p.sounds.length > 0;
const versAtelier = p => el('a', { className: 'button', href: './?' + new URLSearchParams({ movement: p.movement, version: p.version }), ariaLabel: 'Ouvrir dans l’atelier : ' + p.title }, 'Ouvrir dans l’atelier');

/// Où en est la musique (s depuis le début de ce qu'on entend) ; `avant` : il y a combien de secondes.
function position(avant = 0) {
  const passe = lu.paused ? 0 : (performance.now() - luA) / 1000;
  return Math.min(lu.duration, lu.position + (passe - avant) * lu.speed / 100);
}
const mesure = s => { const b = lu.now.bars.filter(b => b.at <= s + 0.05).pop(); return b ? b.bar : 0; };

function montrerMorceau() {
  const n = lu.playing && lu.now;
  $('current').hidden = !n;
  if (!n) { vuMorceau = ''; return; }
  const p = n.piece, cle = JSON.stringify([p, lu.changes, moi]);
  if (cle === vuMorceau) return;
  vuMorceau = cle;
  $('title').textContent = p.title;
  $('by').textContent = [p.composer, auteurs(p)].filter(Boolean).join(', ');
  lignes = [...p.passages.map(x => ({ ...x, prevu: false })), ...lu.changes.map(x => ({ ...x, prevu: true }))].sort((a, b) => a.at - b.at);
  const ici = { movement: '', piece: p };
  $('planNow').hidden = !ecrit() || !p.first;
  $('planNow').onclick = () => prevoir(ici);
  $('openNow').hidden = !p.ready;
  $('openNow').replaceChildren(versAtelier(p));
  $('ownNow').hidden = !changeSeule(p);
  $('ownNow').replaceChildren(ligne('h3', 'Cette version change en route'), ...deLaVersion(p, lu.duration));
  $('rows').replaceChildren(...lignes.map(x => {
    const li = ligne('li', '', x.prevu ? 'change' : '');
    li.append(ligne('span', `mesure ${x.bar}`, 'bar'));
    const dit = ligne('div', x.label);
    if (x.prevu) dit.append(ligne('small', `demandé par ${x.by}`), boutonsLigne(x, ici));
    li.append(dit);
    x.li = li;
    return li;
  }));
}

function montrerSuite() {
  const cle = JSON.stringify([lu.next.map(e => e.piece), moi]);
  if (cle !== vuSuite) {
    vuSuite = cle;
    const demandes = lu.next.map(e => e.piece).filter(q => q.why === 'asked');   // celles-là seules changent de place
    $('pieces').replaceChildren(...lu.next.map(({ piece: p }) => {
      const li = el('li');
      const corps = el('div');
      corps.append(ligne('strong', p.title), ligne('span', [p.composer, auteurs(p), duree(p.seconds)].filter(Boolean).join(' · '), 'soft'));
      const pourquoi = p.why === 'background' ? '' : p.words ? `pour « ${p.words} »${p.by ? `, demandé par ${p.by}` : ''}` : p.by ? `demandé par ${p.by}` : p.why === 'chat' ? 'le chat en a parlé' : '';
      if (pourquoi) corps.append(ligne('span', pourquoi, 'why'));
      if (p.lines.length) corps.append(el('ol', { className: 'lines' }, ...p.lines.map(c => {
        const dit = ligne('div', c.label);
        dit.append(ligne('small', `demandé par ${c.by}`), boutonsLigne(c, { movement: p.movement, piece: p }));
        return el('li', {}, ligne('span', `mesure ${c.bar}`, 'bar'), dit);
      })));
      if (p.passages.length) {
        const d = el('details'), liste = el('ol');
        d.append(ligne('summary', p.passages.length > 1 ? `${p.passages.length} passages` : '1 passage'));
        liste.append(...p.passages.map(x => { const l = el('li'); l.append(ligne('span', `mesure ${x.bar}`, 'bar'), ligne('div', x.label)); return l; }));
        d.append(liste);
        corps.append(d);
      }
      if (changeSeule(p)) corps.append(el('details', {}, ligne('summary', 'La version change en route'), ...deLaVersion(p, p.seconds * p.speed / 100)));
      const actes = p.ready ? [versAtelier(p)] : [];
      if (ecrit() && p.first) actes.push(bouton('Prévoir un changement', () => prevoir({ movement: p.movement, piece: p }), p.title));
      const sien = aMoi(p.by) && (p.id || p.why === 'arrangement');
      if (ecrit() && sien) {
        const i = demandes.indexOf(p);
        if (moi.chief && i > 0) actes.push(bouton('Plus tôt', agir('piece/move', { id: p.id, earlier: true }), p.title));
        if (i >= 0 && i < demandes.length - 1) actes.push(bouton('Plus tard', agir('piece/move', { id: p.id, earlier: false }), p.title));
      }
      // l'arrangement envoyé se désigne par sa version ; un morceau venu tout seul, par son nom
      if (ecrit() && moi.chief) actes.push(bouton('Enlever', agir('piece/remove', { id: p.id, version: p.why === 'arrangement' ? p.version : 0, movement: p.movement }, 'Morceau enlevé de la suite.'), p.title));
      if (actes.length) corps.append(el('div', { className: 'acts' }, ...actes));
      li.append(el('time'), corps);
      return li;
    }));
  }
  [...$('pieces').children].forEach((li, i) => { li.firstChild.textContent = heure(lu.next[i].start); });
  $('nextHead').hidden = !lu.next.length;
  $('uncertain').hidden = !lu.uncertain;
}

// Deux curseurs : la musique, et ce que cette personne entend avec le retard de son stream.
function avancer() {
  if (!lu || !lu.playing || !lu.now) return;
  const ici = position(), la = retard === null ? null : position(retard), total = lu.duration || 1;
  const pour = s => `${Math.max(0, Math.min(100, s / total * 100)).toFixed(2)}%`;
  $('played').style.width = $('head').style.left = pour(ici);
  $('heard').hidden = la === null || la < 0;
  if (la !== null) $('heard').style.left = pour(la);
  const derniere = lu.now.bars.length ? lu.now.bars[lu.now.bars.length - 1].bar : 0;
  $('where').textContent = (lu.paused ? 'En pause, ' : 'La musique joue ') + (mesure(ici) ? `la mesure ${mesure(ici)} sur ${derniere}.` : 'le début.');
  $('delay').textContent =
    retard === null ? 'Quand la voix de la radio dit « top », écrivez « top » dans le chat : cette page montrera aussi ce que vous entendez.'
    : la < 0 ? `Vous entendez encore ce qui précède : le stream a environ ${Math.round(retard)} secondes de retard.`
    : `Vous entendez ${mesure(la) ? `la mesure ${mesure(la)}` : 'le début'}, avec environ ${Math.round(retard)} secondes de retard.`;
  const passage = s => lignes.filter(x => !x.prevu && x.at <= s + 0.05).pop();
  const joue = passage(ici), entendu = la === null || la < 0 ? null : passage(la);
  for (const x of lignes) {
    x.li.classList.toggle('here', x === joue);
    x.li.classList.toggle('heard', x === entendu);
    x.li.classList.toggle('past', x.at < ici && x !== joue);
  }
}

// ---- prévoir un changement, ou en déplacer un
let cible = null, deplace = null;
const changements = {};   // morceau → ses instruments, et par quoi les remplacer
async function instruments() {
  const mvt = cible.piece.movement;
  if (!changements[mvt]) {
    $('instrument').replaceChildren(el('option', { value: '' }, 'Un instant…'));
    $('sound').replaceChildren();
    changements[mvt] = await api('script/choices?movement=' + encodeURIComponent(mvt));
  }
  if (cible.piece.movement !== mvt) return;
  const l = changements[mvt];
  $('instrument').replaceChildren(...(l.length ? l.map(i => el('option', { value: i.id }, i.name)) : [el('option', { value: '' }, 'Aucun ne peut changer ici')]));
  sons();
}
function sons() {
  const i = (changements[cible.piece.movement] || []).find(i => i.id === $('instrument').value);
  $('sound').replaceChildren(...(i ? [...i.choices.map(c => el('option', { value: c.sound }, c.name)), el('option', { value: '' }, 'son instrument d’origine')] : []));
}
function montrerQuoi() {
  for (const e of $('planWhat').querySelectorAll('[data-kind]')) e.hidden = e.dataset.kind !== $('kind').value;
  $('tempoOut').textContent = $('tempo').value === '100' ? 'normal' : $('tempo').value + ' %';
  if ($('kind').value === 'swap') essayer(instruments)();
}
function prevoir(ou, c) {
  cible = ou; deplace = c || null;
  const p = ou.piece, possibles = p.passages.filter(x => x.bar >= p.first && x.bar <= p.last);
  $('planHead').textContent = c ? `Déplacer : ${c.label}` : 'Prévoir un changement';
  $('planPiece').textContent = `${p.title}, mesures ${p.first} à ${p.last}`;
  $('planWhat').hidden = !!c;
  $('planOk').textContent = c ? 'Déplacer' : 'Prévoir';
  const devant = ou.movement ? p.first : Math.min(p.last, mesure(position()) + 8);
  Object.assign($('bar'), { min: p.first, max: p.last, value: c ? c.bar : devant });
  $('passageLine').hidden = !possibles.length;
  $('passage').replaceChildren(el('option', { value: '' }, 'Choisir…'), ...possibles.map(x => el('option', { value: x.bar }, `mesure ${x.bar} : ${x.label}`)));
  montrerQuoi();
  $('plan').returnValue = '';
  $('plan').showModal();
}
$('kind').onchange = $('tempo').oninput = montrerQuoi;
$('instrument').onchange = sons;
$('passage').onchange = () => { if ($('passage').value) $('bar').value = $('passage').value; };
$('plan').onclose = () => {
  if ($('plan').returnValue !== 'ok') return;
  const bar = Number($('bar').value);
  if (deplace) { agir('line/move', { id: deplace.id, bar }, `Déplacé à la mesure ${bar}.`)(); return; }
  const genre = $('kind').value;
  if (genre === 'swap' && !$('instrument').value) { dire('Aucun instrument de ce morceau ne peut changer.', true); return; }
  const what = genre === 'tempo' ? ($('tempo').value === '100' ? 'tempo normal' : `tempo ${$('tempo').value}`)
    : genre === 'echo' ? `echo ${$('echo').value}` : `swap ${$('instrument').value} ${$('sound').value}`.trim();
  agir('line', { movement: cible.movement, bar, what }, `C’est noté pour la mesure ${bar}.`)();
};

// ---- ajouter un morceau
let morceaux = null;
/// Un morceau, tel quel (`a` absent) ou dans la version d'un spectateur.
function choix(m, titre, detail, a) {
  return bouton(el('span', {}, titre, el('small', {}, detail)), () => {
    $('pick').close();
    agir('piece', { movement: m.movement, version: a ? a.id : 0 }, `C’est noté : ${m.title}${a ? `, version de ${a.authors.join(', ')}` : ''}.`)();
  });
}
function montrerChoix() {
  const mots = plain($('search').value).split(/\s+/).filter(Boolean), l = [];
  for (const m of morceaux || []) {
    if (!ofStyle($('style'), m)) continue;
    const nom = plain(m.composer + ' ' + m.title + ' ' + (m.styleWords || '')), trouve = mots.every(w => nom.includes(w));
    // trouvé par les auteurs ou les mots clés de ses versions : celles-là seules, tout de suite visibles
    const versions = trouve ? m.versions : m.versions.filter(a => { const t = nom + ' ' + plain([...a.authors, ...a.keywords].join(' ')); return mots.every(w => t.includes(w)); });
    if (!trouve && !versions.length) continue;
    const de = `${m.composer}, ${duree(m.seconds)}`, li = el('li', { className: 'piece' });
    li.append(trouve ? choix(m, m.title, versions.length ? `${de}, version d’origine` : de) : el('p', {}, m.title, el('small', {}, de)));
    if (versions.length) li.append(el('details', { open: !trouve },
      el('summary', {}, versions.length > 1 ? `${versions.length} versions de spectateurs` : '1 version de spectateur'),
      el('ul', {}, ...versions.map(a => el('li', {}, choix(m, `Version de ${a.authors.join(', ')}`, [`n° ${a.id}`, ...a.keywords].join(' · '), a))))));
    l.push(li);
  }
  $('works').replaceChildren(...(l.length ? l : [ligne('li', morceaux ? 'Rien trouvé.' : 'Un instant…', 'soft')]));
}
$('search').oninput = $('style').onchange = montrerChoix;
$('search').onkeydown = e => { if (e.key === 'Enter') e.preventDefault(); };
$('addPiece').onclick = essayer(async () => {
  $('search').value = '';
  montrerChoix();
  $('pick').showModal();
  morceaux = await api('works');
  fillStyles($('style'), 'Tous les styles', morceaux);
  montrerChoix();
});

// ---- le compte
async function suivreConnexion() {
  const r = await api('me');
  if (r.login) { connexion = null; dire(`Connecté : bonjour ${r.login} !`); await lire(); montrerCompte(); return; }
  if (r.error) dire(r.error, true);
  connexion = r.code ? r : null;
  montrerCompte();
  if (connexion) setTimeout(essayer(suivreConnexion), 3000);
}
function montrerCompte() {
  $('login').hidden = !connexion;
  if (connexion) montrerCode(connexion);
  $('addPiece').hidden = !ecrit();
  $('rule').textContent = moi.chief ? 'Vous modérez : vous pouvez déplacer ou enlever toutes les demandes.'
    : ecrit() ? 'Vous pouvez ajouter un morceau ou prévoir un changement. Chacun ne touche qu’à ses réglages ; les modérateurs peuvent tout modifier.'
    : moi.login ? 'Il faut suivre la chaîne pour écrire ici. Si vous venez de la suivre, attendez cinq minutes.' : 'Connectez-vous pour ajouter un morceau ou prévoir un changement.';
  if (moi.login) $('account').replaceChildren(el('span', {}, moi.login), bouton('Se déconnecter', essayer(async () => { await api('logout', {}); await lire(); })));
  else if (connexion) $('account').replaceChildren();
  else {
    const b = bouton('Se connecter avec Twitch', essayer(async () => { connexion = await api('login', {}); montrerCompte(); setTimeout(essayer(suivreConnexion), 3000); }));
    b.className = 'primary';
    $('account').replaceChildren(b);
  }
}

let attente = 0, enCours = false;
async function lire() {
  // une action attend la lecture en cours, puis relit : elle montre ce qu'elle vient de changer
  while (enCours) await new Promise(r => setTimeout(r, 50));
  enCours = true;
  clearTimeout(attente);
  try {
    const j = await api('schedule');
    lu = j.schedule; luA = performance.now(); retard = j.delay;
    const avant = JSON.stringify(moi);
    moi = { login: j.login, follower: j.follower, chief: j.chief };
    if (JSON.stringify(moi) !== avant || !lire.fait) montrerCompte();
    lire.fait = true;
    $('state').textContent = lu.playing ? '' : 'La musique est arrêtée.';
    montrerMorceau(); montrerSuite(); avancer();
  } catch (e) { $('state').textContent = panne(e); }
  enCours = false;
  attente = setTimeout(lire, document.hidden ? 60000 : relance ? 3000 : 5000);
}
$('reload').onclick = () => location.reload();
document.addEventListener('visibilitychange', () => { if (!document.hidden) lire(); });
setInterval(avancer, 500);
lire();
