'use strict';
// Sans accents ni majuscules, pour chercher.
const plain = s => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

// Liste de morceaux en arborescence : compositeur, puis œuvre si elle a plusieurs morceaux. Le même fichier pour le dock, la
// partition et la page des spectateurs ; chaque page donne ses lignes. Repliée, sauf ce qu'on a ouvert (gardé dans ce navigateur).
// Tout texte passe par textContent.
//   const show = pieceTree(ul, 'folders');
//   show(pieces, openAll)   pieces : { composer, group, current, line: () => <li> }, group '' : directement sous le compositeur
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
        if (shown) out.push(...items.map(x => line(x, 2)));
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

// Choix du son d'une voix : ◀ son ▶ ; un clic sur le son ouvre une recherche et l'arborescence, repliée : type, famille ou synthé, son.
// Le même pour le dock et la page des spectateurs ; chaque page donne ses mots. Un choix laisse la liste ouverte, une seule à la fois.
//   const show = soundPicker(texts);
//   show(box, v)   v : { key, sounds, families, wanted, original, mono, lowest, highest, pick: sound => … }
//   texts : { kind, group, name (s => texte), find, choose, previous, next, original, outOfRange, none, oneNote }
// Un synthé qui ne joue qu'une note à la fois (sound.mono) n'est pas proposé à une voix qui en joue plusieurs (v.mono === false).
function soundPicker(texts) {
  let open = '', search = '';
  const boxes = new Map();
  const kindOf = s => s.kind || 'Samples', groupOf = s => s.group || s.family;   // un cerveau d'avant ce rangement ne donne que la famille
  const button = (name, text, title, onclick) => Object.assign(document.createElement('button'), { type: 'button', className: name, textContent: text, title, onclick });
  const offered = v => v.sounds.filter(s => v.mono !== false || !s.mono || s.sound === v.wanted);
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
    const found = offered(v).filter(s => { const hay = plain([s.sound, texts.name(s), kindOf(s), texts.kind(kindOf(s)), groupOf(s), texts.group(s), ...(s.tags || [])].join(' ')); return words.every(w => hay.includes(w)); });
    found.sort((a, b) => synth(a) - synth(b) || order(a) - order(b) || texts.group(a).localeCompare(texts.group(b)));
    list.tree(found.map(s => ({ composer: texts.kind(kindOf(s)), group: texts.group(s), current: s.sound === v.wanted, line: () => {
      const li = document.createElement('li'), out = s.lowest >= 0 && v.lowest >= 0 && (v.lowest < s.lowest || v.highest > s.highest);
      const b = button('', texts.name(s) + (s.sound === v.original ? ` (${texts.original})` : '') + (out ? ' ⚠ ' + texts.outOfRange : ''), (s.tags || []).join(', '), () => choose(v, s.sound));
      b.dataset.sound = s.sound;
      if (s.sound === v.wanted) li.className = 'current';
      li.append(b);
      return li;
    } })), words.length > 0);
    const note = t => list.append(Object.assign(document.createElement('li'), { className: 'note', textContent: t }));
    if (!found.length) note(texts.none);
    if (v.mono === false && v.sounds.some(s => s.mono)) note(texts.oneNote);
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
