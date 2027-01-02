// Bouton rotatif d'un synthé, commun au dock et à l'atelier. Un vrai <input type="range"> reste dessous : clavier, lecteurs d'écran, et les mêmes événements « input » et « change ».
// Tirer vers le haut ou le bas (Maj : plus fin), flèches, molette après un clic ; double-clic : retour à l'origine (home).
// « change » part quand on lâche, seulement si la valeur a changé. limit : arrêt avant le bout ; steps : une graduation par position ; data : attributs data-* de l'<input>.
class Knob {
  static SWEEP = 270;
  constructor({ name, title = '', min = -100, max = 100, value = 0, home = 0, limit = max, text = String, steps = false, data = {} }) {
    const el = this.element = document.createElement('label');
    el.className = 'knob'; el.title = title;
    el.innerHTML = '<span class="dial"><svg class="scale" viewBox="0 0 100 100" aria-hidden="true"></svg><span class="cap"><img alt=""></span><input type="range" step="1"></span><span class="name"></span><output></output>';
    el.querySelector('img').src = 'knob.svg'; el.querySelector('.name').textContent = name;
    this.input = el.querySelector('input'); Object.assign(this.input, { min, max }); this.input.value = value; Object.assign(this.input.dataset, data);
    Object.assign(this, { min, max, home, text });
    const count = steps ? max - min : 10;   // un choix : une graduation par position
    this.ticks = Array.from({ length: count + 1 }, (_, i) => {
      const a = (i / count - .5) * Knob.SWEEP * Math.PI / 180, major = steps || i % 5 === 0, line = document.createElementNS('http://www.w3.org/2000/svg', 'line');
      const at = (r, x, y) => { line.setAttribute(x, 50 + r * Math.sin(a)); line.setAttribute(y, 50 - r * Math.cos(a)); };
      at(39, 'x1', 'y1'); at(major ? 48 : 44.5, 'x2', 'y2');
      if (major) line.classList.add('major');
      el.querySelector('.scale').append(line);
      return { line, value: min + (max - min) * i / count };
    });
    this.input.addEventListener('input', () => { if (+this.input.value > limit) this.input.value = limit; this.show(); });
    const dial = el.querySelector('.dial'), changed = () => this.input.dispatchEvent(new Event('change', { bubbles: true }));
    let from = null, wheel = null;
    dial.addEventListener('pointerdown', e => { if (e.button) return; e.preventDefault(); this.input.focus({ focusVisible: false }); dial.setPointerCapture(e.pointerId); from = { y: e.clientY, value: +this.input.value, start: +this.input.value }; });
    dial.addEventListener('pointermove', e => {
      if (!from) return;
      from.value = Math.min(limit, Math.max(min, from.value + (from.y - e.clientY) * (max - min) / (e.shiftKey ? 800 : 160))); from.y = e.clientY;
      this.set(Math.round(from.value));
    });
    const drop = () => { const moved = from && from.start !== +this.input.value; from = null; if (moved) changed(); };
    dial.addEventListener('pointerup', drop); dial.addEventListener('pointercancel', drop);
    el.addEventListener('click', e => e.preventDefault());
    dial.addEventListener('wheel', e => {
      if (document.activeElement !== this.input) return;
      e.preventDefault(); this.set(Math.min(max, Math.max(min, +this.input.value - Math.sign(e.deltaY) * (steps ? 1 : Math.max(2, Math.round((max - min) / 100))))));
      clearTimeout(wheel); wheel = setTimeout(changed, 400);
    }, { passive: false });
    dial.addEventListener('dblclick', () => { if (+this.input.value !== home) { this.set(home); changed(); } });
    this.show();
  }
  set(value) { if (+this.input.value === value) return; this.input.value = value; this.input.dispatchEvent(new Event('input', { bubbles: true })); }
  show() {
    const v = +this.input.value, low = Math.min(v, this.home), high = Math.max(v, this.home);
    this.element.style.setProperty('--turn', ((v - this.min) / (this.max - this.min) - .5) * Knob.SWEEP + 'deg');
    for (const t of this.ticks) t.line.classList.toggle('lit', t.value >= low - .01 && t.value <= high + .01);
    this.element.classList.toggle('changed', v !== this.home);
    this.element.querySelector('output').textContent = this.text(v);
  }
}
