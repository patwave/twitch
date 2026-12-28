'use strict';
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
