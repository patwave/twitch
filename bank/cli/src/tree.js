'use strict';
// Sans accents ni majuscules, pour chercher.
const plain = s => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

// Liste de morceaux en arborescence : compositeur, puis œuvre si elle a plusieurs morceaux. Le même fichier pour le dock, la
// partition et la page des spectateurs ; chaque page donne ses lignes. Repliée, sauf ce qu'on a ouvert (gardé dans ce navigateur).
// Tout texte passe par textContent.
//   const show = pieceTree(ul, 'folders');
//   show(pieces, openAll)   pieces : { composer, group, sub, current, line: () => <li> }, group '' : directement sous le compositeur ;
//   sub (facultatif) : un dossier de plus sous group, s'il y en a plusieurs
// keepOrder : garder l'ordre reçu, au lieu de trier le premier niveau par nom de famille
function pieceTree(list, storageKey, keepOrder) {
  let open = new Set(), last = [[], false];
  try { open = new Set(JSON.parse(localStorage.getItem(storageKey) || '[]')); } catch { /* rien de gardé */ }
  list.classList.add('tree');
  const make = (tag, name, text) => { const e = document.createElement(tag); e.className = name; e.textContent = text; return e; };
  const byKey = (items, key) => {
    const groups = new Map();
    for (const i of items) { if (!groups.has(i[key])) groups.set(i[key], []); groups.get(i[key]).push(i); }
    return groups;
  };
  const surname = c => c.split(' ').pop();
  function folder(path, name, items, isOpen, level) {
    const li = make('li', 'folder level' + level + (items.some(i => i.current) ? ' playing' : ''), ''), b = make('button', '', '');
    b.type = 'button'; b.dataset.folder = path; b.setAttribute('aria-expanded', isOpen);
    b.append(make('span', 'arrow', isOpen ? '▾' : '▸'), make('span', 'name', name), make('span', 'count', items.length));
    li.append(b);
    return li;
  }
  function line(i, level) { const li = i.line(); li.classList.add('piece', 'level' + level); return li; }
  function show(pieces, openAll) {
    last = [pieces, openAll];
    const held = list.contains(document.activeElement) ? document.activeElement.dataset.folder : undefined, out = [];
    const composers = [...byKey(pieces, 'composer')];
    if (!keepOrder) composers.sort((a, b) => surname(a[0]).localeCompare(surname(b[0])));
    for (const [composer, all] of composers) {
      const isOpen = openAll || open.has(composer);
      out.push(folder(composer, composer, all, isOpen, 0));
      if (!isOpen) continue;
      const done = new Set();
      for (const i of all) {
        if (!i.group) { out.push(line(i, 1)); continue; }
        if (done.has(i.group)) continue;
        done.add(i.group);
        const path = composer + '/' + i.group, items = all.filter(x => x.group === i.group), shown = openAll || open.has(path);
        out.push(folder(path, i.group, items, shown, 1));
        if (!shown) continue;
        const subs = byKey(items, 'sub');
        if (subs.size < 2) { out.push(...items.map(x => line(x, 2))); continue; }
        for (const [sub, inside] of subs) {
          if (!sub) { out.push(...inside.map(x => line(x, 2))); continue; }
          const at = path + '/' + sub, visible = openAll || open.has(at);
          out.push(folder(at, sub, inside, visible, 2));
          if (visible) out.push(...inside.map(x => line(x, 3)));
        }
      }
    }
    list.replaceChildren(...out);
    if (held !== undefined) list.querySelector(`[data-folder="${CSS.escape(held)}"]`)?.focus({ preventScroll: true });
  }
  list.addEventListener('click', e => {
    const b = e.target.closest('[data-folder]');
    if (!b || last[1]) return;   // un filtre montre tout ce qu'il trouve
    if (!open.delete(b.dataset.folder)) open.add(b.dataset.folder);
    try { localStorage.setItem(storageKey, JSON.stringify([...open])); } catch { /* navigateur sans mémoire */ }
    show(...last);
  });
  return show;
}

// Le menu des styles présents dans ces morceaux, avec leur nombre ; caché s'il n'y en a pas (un cerveau d'avant ne les donne pas).
function fillStyles(menu, all, pieces) {
  const count = new Map(), chosen = menu.value;
  for (const p of pieces) for (const s of p.styles || []) count.set(s, (count.get(s) || 0) + 1);
  const option = (value, text) => Object.assign(document.createElement('option'), { value, textContent: text });
  menu.replaceChildren(option('', all), ...[...count].sort((a, b) => a[0].localeCompare(b[0], 'fr')).map(([s, n]) => option(s, `${s} (${n})`)));
  menu.value = count.has(chosen) ? chosen : '';
  menu.hidden = !count.size;
}
const ofStyle = (menu, piece) => !menu.value || (piece.styles || []).includes(menu.value);

// Choix du son d'une voix : ◀ son ▶ ; un clic sur le son ouvre une recherche et l'arborescence, repliée : type, famille ou synthé, catégorie, son.
// Le même pour le dock et la page des spectateurs ; chaque page donne ses mots. Un choix laisse la liste ouverte, une seule à la fois.
//   const show = soundPicker(texts);
//   show(box, v)   v : { key, sounds, families, wanted, original, mono, lowest, highest, pick: sound => … }
//   texts : { kind, group, sub (catégorie dans un synthé, '' : aucune), name (s => texte), find, choose, previous, next, original, outOfRange, none, oneNote }
// Un synthé qui ne joue qu'une note à la fois (sound.mono) n'est pas proposé à une voix qui en joue plusieurs (v.mono === false).
// Un kit de batterie n'est proposé qu'à la batterie, qui n'a pas d'autre choix.
function soundPicker(texts) {
  let open = '', search = '';
  const boxes = new Map();
  const kindOf = s => s.kind || 'Samples', groupOf = s => s.group || s.family;   // un cerveau d'avant ce rangement ne donne que la famille
  const button = (name, text, title, onclick) => Object.assign(document.createElement('button'), { type: 'button', className: name, textContent: text, title, onclick });
  const isKit = s => !!s && s.family === 'drums';
  const offered = v => {
    const drums = isKit(v.sounds.find(s => s.sound === v.original));
    return v.sounds.filter(s => s.sound === v.wanted || isKit(s) === drums && (v.mono !== false || !s.mono));
  };
  function choose(v, sound) { if (sound && sound !== v.wanted) v.pick(sound); }
  function step(v, by) {   // le son d'à côté : même famille, ou même synthé et catégorie
    const now = v.sounds.find(s => s.sound === v.wanted), list = offered(v).filter(s => !now || kindOf(s) === kindOf(now) && groupOf(s) === groupOf(now)).map(s => s.sound);
    choose(v, list[(list.indexOf(v.wanted) + by + list.length) % list.length]);
  }
  function toggle(v) {
    const before = open;
    open = open === v.key ? '' : v.key;
    search = '';
    try { localStorage.removeItem('sounds'); } catch { /* navigateur sans mémoire */ }
    for (const key of [before, v.key]) if (boxes.has(key) && boxes.get(key)[0].isConnected) show(...boxes.get(key));
  }
  function fill(list, v) {
    const order = s => { const i = v.families.indexOf(s.family); return i < 0 ? v.families.length : i; };
    const synth = s => kindOf(s) === 'Synths' ? 0 : 1;   // les synthés d'abord
    const words = plain(search).split(/\s+/).filter(Boolean);   // dans le nom, le dossier ou les étiquettes
    const found = offered(v).filter(s => { const hay = plain([s.sound, texts.name(s), kindOf(s), texts.kind(kindOf(s)), groupOf(s), texts.group(s), texts.sub(s), ...(s.tags || [])].join(' ')); return words.every(w => hay.includes(w)); });
    found.sort((a, b) => synth(a) - synth(b) || order(a) - order(b) || texts.group(a).localeCompare(texts.group(b)) || texts.sub(a).localeCompare(texts.sub(b)));
    list.tree(found.map(s => ({ composer: texts.kind(kindOf(s)), group: texts.group(s), sub: texts.sub(s), current: s.sound === v.wanted, line: () => {
      const li = document.createElement('li'), out = s.lowest >= 0 && v.lowest >= 0 && (v.lowest < s.lowest || v.highest > s.highest);
      const b = button('', texts.name(s) + (s.sound === v.original ? ` (${texts.original})` : '') + (out ? ' ⚠ ' + texts.outOfRange : ''), (s.tags || []).join(', '), () => choose(v, s.sound));
      b.dataset.sound = s.sound;
      if (s.sound === v.wanted) li.className = 'current';
      li.append(b);
      return li;
    } })), words.length > 0);
    const note = t => list.append(Object.assign(document.createElement('li'), { className: 'note', textContent: t }));
    if (!found.length) note(texts.none);
    if (v.mono === false && v.sounds.some(s => s.mono) && !isKit(v.sounds.find(s => s.sound === v.original))) note(texts.oneNote);
  }
  function show(box, v) {
    boxes.set(v.key, [box, v]);
    const at = box.contains(document.activeElement) ? document.activeElement : null, held = at && (at.dataset.sound ? `[data-sound="${CSS.escape(at.dataset.sound)}"]` : '.' + at.className);
    const isOpen = open === v.key, now = v.sounds.find(s => s.sound === v.wanted) || { sound: v.wanted, family: '' }, row = document.createElement('div');
    const main = button('sound', texts.name(now) + (v.wanted === v.original && texts.showOriginal ? ` (${texts.original})` : ''), texts.choose, () => toggle(v));
    main.setAttribute('aria-expanded', isOpen);
    main.append(Object.assign(document.createElement('span'), { textContent: isOpen ? '▴' : '▾' }));
    const back = button('preceding', '◀', texts.previous, () => step(v, -1)), on = button('following', '▶', texts.next, () => step(v, 1));
    back.setAttribute('aria-label', texts.previous); on.setAttribute('aria-label', texts.next);
    row.className = 'pick';
    row.append(back, main, on);
    box.classList.add('soundpicker');
    box.replaceChildren(row);
    if (isOpen) {
      const field = Object.assign(document.createElement('input'), { type: 'search', className: 'findsound', placeholder: texts.find, ariaLabel: texts.find, value: search });
      const list = document.createElement('ul');
      list.tree = pieceTree(list, 'sounds', true);
      list.classList.add('sounds');
      field.oninput = () => { search = field.value; fill(list, v); };
      box.append(field, list);
      fill(list, v);
    }
    if (held) box.querySelector(held)?.focus({ preventScroll: true });
  }
  return show;
}

// Les mains d'un piano, reconnues à leur nom (« piano, main droite »), la droite d'abord ; null sans les deux.
const HAND = /^(.*?)main (droite|gauche)\b/;
function handsOf(voices) {
  const right = voices.find(v => (HAND.exec(v.name) || [])[2] === 'droite');
  if (!right) return null;
  const start = HAND.exec(right.name)[1], others = voices.filter(v => v !== right && (HAND.exec(v.name) || [])[1] === start);
  return others.length ? [right, ...others] : null;
}
// Une seule voix pour la page : ce qu'on y règle va à toutes les mains.
const joinHands = hands => ({ ...hands[0], name: HAND.exec(hands[0].name)[1] + 'les deux mains', hands, mono: hands.every(v => v.mono),
  lowest: Math.min(...hands.map(v => v.lowest)), highest: Math.max(...hands.map(v => v.highest)) });
// Pareilles partout, d'après ce que la page en lit : on peut les montrer ensemble sans rien changer.
const sameHands = (hands, read) => !!hands && new Set(hands.map(v => JSON.stringify(read(v)))).size === 1;
// Les blocs à montrer : les mains en un seul, à la place de la première, ou chaque voix à part.
const voiceBlocks = (voices, together) => {
  const hands = handsOf(voices);
  if (!hands || !together) return voices;
  const first = voices.find(v => hands.includes(v));
  return voices.flatMap(v => v === first ? [joinHands(hands)] : hands.includes(v) ? [] : [v]);
};
