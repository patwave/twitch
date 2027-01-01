// L'heure qui vient (Schedule.fs), en lecture seule : le morceau en cours avec son curseur, ses passages et les changements prévus, puis les suivants.
const el = (tag, texte, classe) => { const e = document.createElement(tag); if (texte) e.textContent = texte; if (classe) e.className = classe; return e; };
const duree = s => { const t = Math.round(s); return `${Math.floor(t / 60)}:${String(t % 60).padStart(2, '0')}`; };
const heure = s => new Date(Date.now() + s * 1000).toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
const auteurs = p => p.credits.length ? `version de ${p.credits.join(', ')}` : '';

let lu = null, luA = 0, retard = null, vuMorceau = '', vuSuite = '', lignes = [];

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
  const p = n.piece, cle = JSON.stringify([p, lu.changes]);
  if (cle === vuMorceau) return;
  vuMorceau = cle;
  $('title').textContent = p.title;
  $('by').textContent = [p.composer, auteurs(p)].filter(Boolean).join(', ');
  lignes = [...p.passages.map(x => ({ ...x, prevu: false })), ...lu.changes.map(x => ({ ...x, prevu: true }))].sort((a, b) => a.at - b.at);
  $('rows').replaceChildren(...lignes.map(x => {
    const li = el('li', '', x.prevu ? 'change' : '');
    li.append(el('span', `mesure ${x.bar}`, 'bar'));
    const dit = el('div', x.label);
    if (x.prevu) dit.append(el('small', `demandé par ${x.by}`));
    li.append(dit);
    x.li = li;
    return li;
  }));
}

function montrerSuite() {
  const cle = JSON.stringify(lu.next.map(e => e.piece));
  if (cle !== vuSuite) {
    vuSuite = cle;
    $('pieces').replaceChildren(...lu.next.map(({ piece: p }) => {
      const li = el('li');
      const corps = el('div');
      corps.append(el('strong', p.title), el('span', [p.composer, auteurs(p), duree(p.seconds)].filter(Boolean).join(' · '), 'soft'));
      const pourquoi = p.why === 'background' ? '' : p.words ? `pour « ${p.words} »${p.by ? `, demandé par ${p.by}` : ''}` : p.by ? `demandé par ${p.by}` : p.why === 'chat' ? 'le chat en a parlé' : '';
      if (pourquoi) corps.append(el('span', pourquoi, 'why'));
      if (p.passages.length) {
        const d = el('details'), liste = el('ol');
        d.append(el('summary', p.passages.length > 1 ? `${p.passages.length} passages` : '1 passage'));
        liste.append(...p.passages.map(x => { const l = el('li'); l.append(el('span', `mesure ${x.bar}`, 'bar'), el('div', x.label)); return l; }));
        d.append(liste);
        corps.append(d);
      }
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

let attente = 0, enCours = false;
async function lire() {
  if (enCours) return;
  enCours = true;
  clearTimeout(attente);
  try {
    const j = await api('schedule');
    lu = j.schedule; luA = performance.now(); retard = j.delay;
    $('state').textContent = lu.playing ? '' : 'La musique est arrêtée.';
    montrerMorceau(); montrerSuite(); avancer();
  } catch (e) { $('state').textContent = e.message; }
  enCours = false;
  attente = setTimeout(lire, document.hidden ? 60000 : 5000);
}
$('reload').onclick = () => location.reload();
document.addEventListener('visibilitychange', () => { if (!document.hidden) lire(); });
setInterval(avancer, 500);
lire();
