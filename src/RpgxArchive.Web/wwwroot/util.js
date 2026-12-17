const cache = new Map();

async function api(path) {
  if (cache.has(path)) return cache.get(path);
  const promise = fetch(path).then(r => {
    if (!r.ok) throw new Error(`${r.status} ${path}`);
    return r.json();
  });
  cache.set(path, promise);
  promise.catch(() => cache.delete(path));
  return promise;
}

function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs || {})) {
    if (value === null || value === undefined || value === false) continue;
    if (key.startsWith('on')) el.addEventListener(key.slice(2), value);
    else if (key === 'class') el.className = value;
    else if (key === 'html') el.innerHTML = value;
    else el.setAttribute(key, value === true ? '' : value);
  }
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    el.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return el;
}

const assetUrl = path => path ? '/asset/' + path.split('/').map(encodeURIComponent).join('/') : '';
const voiceUrl = path => '/voice/' + path.split('/').map(encodeURIComponent).join('/');

function img(path, attrs = {}) {
  if (!path) return h('div', { class: (attrs.class || '') + ' thumb' });
  return h('img', { loading: 'lazy', decoding: 'async', alt: '', src: assetUrl(path), ...attrs });
}

const lightbox = {
  open(path) {
    const box = document.getElementById('lightbox');
    box.querySelector('img').src = assetUrl(path);
    box.querySelector('.caption').textContent = path;
    box.hidden = false;
  },
  close() {
    const box = document.getElementById('lightbox');
    box.hidden = true;
    box.querySelector('img').removeAttribute('src');
  },
};

const player = {
  audio: new Audio(),
  button: null,
  onEnded: null,
  play(path, button, onEnded) {
    if (this.button === button && !this.audio.paused) {
      this.stop();
      return;
    }
    this.stop();
    this.button = button;
    this.onEnded = onEnded || null;
    button?.classList.add('playing');
    this.audio.src = voiceUrl(path);
    this.audio.play().catch(() => this.stop());
  },
  stop() {
    this.audio.pause();
    this.button?.classList.remove('playing');
    this.button = null;
    this.onEnded = null;
  },
};
player.audio.addEventListener('ended', () => {
  const next = player.onEnded;
  player.button?.classList.remove('playing');
  player.button = null;
  player.onEnded = null;
  next?.();
});
player.audio.addEventListener('error', () => player.stop());

function playButton(path, onEnded) {
  const button = h('button', { class: 'play', title: 'Play' }, '▶');
  button.addEventListener('click', () => player.play(path, button, onEnded));
  return button;
}

const settings = {
  get r18() { return localStorage.getItem('r18') !== '0'; },
  set r18(value) { localStorage.setItem('r18', value ? '1' : '0'); },
};

function debounce(fn, ms = 200) {
  let timer;
  return (...args) => { clearTimeout(timer); timer = setTimeout(() => fn(...args), ms); };
}

function foldRomaji(text) {
  return text.normalize('NFKD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
    .replace(/[^a-z0-9]/g, '')
    .replace(/sh/g, 's').replace(/ch|j/g, 'z').replace(/tsu/g, 'tu').replace(/fu/g, 'hu').replace(/l/g, 'r').replace(/v/g, 'b')
    .replace(/([a-z])\1+/g, '$1').replace(/ou/g, 'o');
}

function matchesQuery(query, ...fields) {
  if (!query) return true;
  const present = fields.filter(Boolean);
  const haystack = present.join(' ').toLowerCase();
  let folded = null;
  return query.toLowerCase().split(/\s+/).filter(Boolean).every(term => {
    if (haystack.includes(term)) return true;
    if (!/^[a-z0-9\-']+$/.test(term)) return false;
    folded ??= present.map(foldRomaji).join(' ');
    return folded.includes(foldRomaji(term));
  });
}
