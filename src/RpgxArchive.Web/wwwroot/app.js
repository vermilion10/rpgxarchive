const app = document.getElementById('app');
const state = { units: {}, cards: {}, runes: {}, items: {}, stories: {} };
const BATCH = 240;
let activePlayer = null;

const routes = [
  [/^#\/?$/, home],
  [/^#\/units$/, units],
  [/^#\/units\/(.+)$/, unit],
  [/^#\/cards$/, cards],
  [/^#\/cards\/(.+)$/, card],
  [/^#\/stories$/, stories],
  [/^#\/story\/(.+)$/, story],
  [/^#\/play\/(.+)$/, play],
  [/^#\/runes$/, runes],
  [/^#\/items$/, items],
  [/^#\/browse$/, browse],
];

async function route() {
  player.stop();
  activePlayer?.dispose();
  activePlayer = null;
  const hash = location.hash || '#/';
  for (const link of document.querySelectorAll('#nav a')) {
    link.classList.toggle('active', hash.startsWith(link.getAttribute('href')));
  }
  for (const [pattern, page] of routes) {
    const match = hash.match(pattern);
    if (!match) continue;
    app.replaceChildren(h('p', { class: 'empty' }, 'Loading…'));
    try {
      const view = await page(...match.slice(1).map(decodeURIComponent));
      app.replaceChildren(view);
    } catch (error) {
      app.replaceChildren(h('p', { class: 'empty' }, `Could not load this page: ${error.message}`));
    }
    window.scrollTo(0, 0);
    return;
  }
  app.replaceChildren(h('p', { class: 'empty' }, 'Page not found.'));
}

function visibleR18(entry) {
  return settings.r18 || !entry.r18;
}

function progressiveGrid(entries, render, className = 'grid') {
  const grid = h('div', { class: className });
  let shown = 0;
  const more = h('button', {}, 'Show more');
  const pager = h('div', { class: 'pager' }, more, h('span', { class: 'muted small' }));
  const step = () => {
    grid.append(...entries.slice(shown, shown + BATCH).map(render));
    shown = Math.min(entries.length, shown + BATCH);
    pager.lastChild.textContent = `${shown} of ${entries.length}`;
    more.hidden = shown >= entries.length;
  };
  more.addEventListener('click', step);
  step();
  return h('div', {}, entries.length ? grid : h('p', { class: 'empty' }, 'Nothing matches.'), pager);
}

function filterBar(saved, controls, onChange) {
  const bar = h('div', { class: 'toolbar' });
  for (const control of controls) {
    let input;
    if (control.options) {
      input = h('select', {},
        h('option', { value: '' }, control.label),
        control.options.map(o => h('option', { value: o.value, selected: String(saved[control.key] ?? '') === String(o.value) }, o.label)));
      input.addEventListener('change', () => { saved[control.key] = input.value; onChange(); });
    } else {
      input = h('input', { type: 'search', placeholder: control.label, value: saved[control.key] || '' });
      input.addEventListener('input', debounce(() => { saved[control.key] = input.value; onChange(); }));
    }
    bar.append(input);
  }
  return bar;
}

async function home() {
  const s = await api('/api/summary');
  const stat = (label, value, href) => h('a', { class: 'stat', href }, h('b', {}, value.toLocaleString()), h('span', { class: 'muted' }, label));
  return h('div', {},
    h('h1', {}, 'RPGX Archive'),
    h('p', { class: 'muted' },
      `${s.assets.toLocaleString()} assets in ${s.bundles.toLocaleString()} bundles (${(s.size / 2 ** 30).toFixed(2)} GiB). `,
      s.offline ? 'Offline: only mirrored files are available.' : 'Files are fetched and cached the first time they are opened.'),
    h('div', { class: 'stats' },
      stat('Units', s.units, '#/units'),
      stat('Arena cards', s.cards, '#/cards'),
      stat('Library stories', s.stories, '#/stories'),
      stat('Runes', s.runes, '#/runes'),
      stat('Items', s.items, '#/items')),
    s.tablesUpdated ? h('p', { class: 'muted small' }, `Game data exported ${new Date(s.tablesUpdated).toLocaleString()}`) : null);
}

async function units() {
  const [list, summary] = await Promise.all([api('/api/units'), api('/api/summary')]);
  const saved = state.units;
  const results = h('div');
  const render = () => {
    const entries = list.filter(u =>
      matchesQuery(saved.q, u.name, u.nameEn, u.title, u.id) &&
      (!saved.element || String(u.element) === saved.element) &&
      (!saved.rarity || String(u.rarity) === saved.rarity));
    if (saved.sort === 'released') entries.sort((a, b) => (b.released || '').localeCompare(a.released || ''));
    results.replaceChildren(progressiveGrid(entries, u =>
      h('a', { class: 'tile', href: `#/units/${u.id}` },
        img(u.icon, { class: 'thumb' }),
        h('span', { class: 'name', title: u.name }, u.name),
        u.title ? h('p', {}, u.title) : null,
        h('span', { class: 'meta' }, h('span', { class: 'pill rarity' }, u.rarityName), h('span', { class: 'pill' }, u.elementName),
          u.limited ? h('span', { class: 'pill' }, 'Limited') : null))));
  };
  render();
  return h('div', {},
    h('h1', {}, 'Units'),
    filterBar(saved, [
      { key: 'q', label: 'Search name, title or id' },
      { key: 'element', label: 'All elements', options: summary.elements.map(e => ({ value: e.id, label: e.name })) },
      { key: 'rarity', label: 'All rarities', options: summary.rarities.map(r => ({ value: r.id, label: r.name })) },
      { key: 'sort', label: 'Sort by id', options: [{ value: 'released', label: 'Newest first' }] },
    ], render),
    results);
}

function artViewer(images) {
  const main = images.filter(visibleR18);
  if (!main.length) return h('div', { class: 'hero' }, h('div', { class: 'empty' }, 'No art'));
  const picture = img(main[0].path);
  picture.addEventListener('click', () => lightbox.open(picture.dataset.path || main[0].path));
  picture.dataset.path = main[0].path;
  const buttons = main.filter(i => ['XL', 'L', 'LDiff', 'M'].includes(i.folder)).map(i => {
    const button = h('button', {}, `${i.folder}${i.r18 ? ' R18' : ''} ${i.path.match(/_(\d+)\.png$/)?.[1] ?? ''}`.trim());
    button.addEventListener('click', () => {
      picture.src = assetUrl(i.path);
      picture.dataset.path = i.path;
      buttons.forEach(b => b.classList.toggle('active', b === button));
    });
    return button;
  });
  buttons[0]?.classList.add('active');
  return h('div', { class: 'hero' }, picture, h('div', { class: 'switch' }, buttons));
}

function gallery(images) {
  return h('div', { class: 'gallery' }, images.filter(visibleR18).map(i => {
    const picture = img(i.path ?? i);
    picture.addEventListener('click', () => lightbox.open(i.path ?? i));
    return h('figure', {}, picture, h('figcaption', {}, (i.path ?? i).split('/').slice(-2).join('/')));
  }));
}

function skillBlock(skill) {
  return h('div', { class: 'skill' },
    h('div', { class: 'head' },
      h('b', {}, skill.name),
      skill.useSp ? h('span', { class: 'pill' }, `SP ${skill.useSp}`) : null,
      skill.levels > 1 ? h('span', { class: 'pill' }, `Lv ${skill.levels}`) : null,
      skill.cutIn ? h('span', { class: 'pill' }, 'Cut-in') : null),
    h('div', { class: 'muted' }, skill.detail));
}

function formPanel(form) {
  const stats = Object.entries(form.stats);
  return h('div', {},
    h('div', { class: 'facts' },
      h('dt', {}, 'Rarity'), h('dd', {}, form.rarityName),
      h('dt', {}, 'Max level'), h('dd', {}, form.levelMax),
      h('dt', {}, 'SP charge'), h('dd', {}, form.spCharge),
      h('dt', {}, 'Unit id'), h('dd', {}, form.id)),
    h('table', {},
      h('thead', {}, h('tr', {}, h('th', {}, ''), stats.map(([k]) => h('th', {}, k.toUpperCase())))),
      h('tbody', {},
        h('tr', {}, h('th', {}, 'Lv 1'), stats.map(([, v]) => h('td', { class: 'num' }, v[0]))),
        h('tr', {}, h('th', {}, 'Max'), stats.map(([, v]) => h('td', { class: 'num' }, v[1]))))),
    form.leaderSkill ? h('div', {}, h('h3', { style: 'margin-top:14px' }, 'Leader skill'),
      skillBlock({ name: form.leaderSkill.name, detail: form.leaderSkill.detail })) : null,
    h('h3', { style: 'margin-top:14px' }, 'Skills'),
    h('div', { class: 'list' }, form.skills.map(skillBlock)));
}

function tabs(entries) {
  const body = h('div');
  const bar = h('div', { class: 'tabs' });
  entries.forEach(([label, render], index) => {
    const button = h('button', {}, label);
    button.addEventListener('click', () => {
      bar.querySelectorAll('button').forEach(b => b.classList.toggle('active', b === button));
      body.replaceChildren(render());
    });
    bar.append(button);
    if (index === entries.length - 1) {
      button.classList.add('active');
      body.replaceChildren(render());
    }
  });
  return h('div', {}, bar, body);
}

function voiceList(voices) {
  const visible = voices.filter(visibleR18);
  if (!visible.length) return h('p', { class: 'muted' }, 'No voices recorded.');
  return h('div', { class: 'list' }, visible.map(v =>
    h('div', { class: 'row' },
      playButton(v.path),
      h('div', { class: 'body' },
        h('div', { class: 'label' }, v.label, v.r18 ? ' ' : '', v.r18 ? h('span', { class: 'pill r18' }, 'R18') : null,
          v.guess ? h('span', { class: 'muted small', title: 'Slot not listed in the voice table' }, ' · extra') : null),
        v.text ? h('div', {}, v.text) : null))));
}

function sceneList(scenes) {
  if (!scenes.length) return h('p', { class: 'muted' }, 'No scenes.');
  return h('div', { class: 'list' }, scenes.map(s => {
    const stills = (s.stills || []).filter(p => settings.r18 || !p.includes('_r18'));
    const thumb = stills[0] ? img(stills[0]) : null;
    thumb?.addEventListener('click', () => lightbox.open(stills[0]));
    return h('div', { class: 'row scene' },
      thumb,
      h('div', { class: 'body' },
        h('a', { href: `#/story/${s.script}` }, s.detail || s.script),
        h('div', { class: 'muted small' },
          s.script,
          s.trust ? ` · trust ${s.trust}` : '',
          s.spineScript ? ` · animated: ${s.spineScript}` : '')));
  }));
}

async function unit(id) {
  const u = await api(`/api/units/${id}`);
  return h('div', {},
    h('p', {}, h('a', { href: '#/units' }, '← Units')),
    h('div', { class: 'detail' },
      artViewer(u.images),
      h('div', {},
        h('h1', {}, u.title ? `${u.title} ` : '', u.name),
        h('div', { class: 'meta' }, h('span', { class: 'pill' }, u.elementName), u.limited ? h('span', { class: 'pill' }, 'Limited') : null),
        h('dl', { class: 'facts' },
          h('dt', {}, 'Voice'), h('dd', {}, u.voiceActor || '—'),
          h('dt', {}, 'Illustrator'), h('dd', {}, u.illustrator || '—'),
          h('dt', {}, 'Released'), h('dd', {}, u.released || '—'),
          h('dt', {}, 'Id'), h('dd', {}, u.id)),
        u.profile ? h('div', { class: 'prose' }, u.profile) : null,
        h('h2', {}, 'Forms'),
        tabs(u.forms.map((f, i) => [`${f.rarityName}${i ? ` +${f.evolution}` : ''}`, () => formPanel(f)])),
        h('h2', {}, 'Voices'),
        voiceList(u.voices),
        h('h2', {}, 'Scenes'),
        sceneList(u.scenes),
        h('h2', {}, 'Images'),
        gallery(u.images))));
}

async function cards() {
  const list = await api('/api/cards');
  const saved = state.cards;
  const results = h('div');
  const render = () => {
    const entries = list.filter(c => matchesQuery(saved.q, c.name, c.title, c.id, c.illustrator, c.voiceActor) &&
      (!saved.rarity || String(c.rarity) === saved.rarity));
    results.replaceChildren(progressiveGrid(entries, c =>
      h('a', { class: 'tile', href: `#/cards/${c.id}` },
        settings.r18 ? img(c.icon, { class: 'thumb portrait' }) : h('div', { class: 'thumb portrait' }),
        h('span', { class: 'name', title: c.name }, c.name),
        c.title ? h('p', {}, c.title) : null,
        h('span', { class: 'meta' }, h('span', { class: 'pill rarity' }, c.rarityName), h('span', { class: 'pill' }, c.id)))));
  };
  render();
  const rarities = [...new Set(list.map(c => c.rarity))].sort().map(r => ({ value: r, label: list.find(c => c.rarity === r).rarityName }));
  return h('div', {},
    h('h1', {}, 'Arena cards'),
    settings.r18 ? null : h('p', { class: 'muted' }, 'Arena card art is R18; turn on R18 to see it.'),
    filterBar(saved, [
      { key: 'q', label: 'Search name, illustrator, voice' },
      { key: 'rarity', label: 'All rarities', options: rarities },
    ], render),
    results);
}

async function card(id) {
  const c = await api(`/api/cards/${id}`);
  const images = c.images.map(p => ({ path: p, folder: p.split('/').at(-2), r18: true }));
  return h('div', {},
    h('p', {}, h('a', { href: '#/cards' }, '← Arena cards')),
    h('div', { class: 'detail' },
      artViewer(images),
      h('div', {},
        h('h1', {}, c.title ? `${c.title} ` : '', c.name),
        h('dl', { class: 'facts' },
          h('dt', {}, 'Rarity'), h('dd', {}, c.rarityName),
          h('dt', {}, 'Voice'), h('dd', {}, c.voiceActor || '—'),
          h('dt', {}, 'Illustrator'), h('dd', {}, c.illustrator || '—'),
          h('dt', {}, 'Union'), h('dd', {}, c.union),
          h('dt', {}, 'Id'), h('dd', {}, c.id)),
        h('h2', {}, 'Scenes'),
        settings.r18 ? sceneList(c.scenes) : h('p', { class: 'muted' }, 'Hidden while R18 is off.'),
        c.schedules.length ? h('div', {}, h('h2', {}, 'Sale periods'),
          h('table', {}, h('tbody', {}, c.schedules.map(s => h('tr', {}, h('td', {}, s.start), h('td', {}, s.end)))))) : null,
        h('h2', {}, 'Images'),
        gallery(images))));
}

async function stories() {
  const list = await api('/api/stories');
  const saved = state.stories;
  const types = [...new Map(list.map(s => [s.type, s.typeName])).entries()];
  saved.type ??= String(types[0]?.[0] ?? '');
  const results = h('div');
  const render = () => {
    const entries = list.filter(s => String(s.type) === saved.type &&
      matchesQuery(saved.q, s.title, s.key, ...s.episodes.map(e => e.title)));
    if (saved.order !== 'asc') entries.reverse();
    results.replaceChildren(h('div', { class: 'list' }, entries.map(s =>
      h('details', { class: 'row story-group' },
        h('summary', {},
          s.banner ? img(s.banner) : null,
          h('div', { class: 'body' },
            h('b', {}, s.title),
            h('div', { class: 'muted small' },
              [s.key, s.released, `${s.episodes.length} episode${s.episodes.length === 1 ? '' : 's'}`,
                s.period ? `event ${s.period.start} – ${s.period.end}` : null].filter(Boolean).join(' · ')))),
        h('ol', {}, s.episodes.map(e => h('li', {},
          h('a', { href: `#/story/${e.script}` }, e.title || e.script),
          h('span', { class: 'muted small' }, ` ${e.script}${e.released ? ' · ' + e.released : ''}`))))))));
  };
  render();
  return h('div', {},
    h('h1', {}, 'Stories'),
    filterBar(saved, [
      { key: 'type', label: 'Type', options: types.map(([value, label]) => ({ value, label })) },
      { key: 'q', label: 'Search titles' },
      { key: 'order', label: 'Newest first', options: [{ value: 'asc', label: 'Oldest first' }] },
    ], render),
    results);
}

async function story(name) {
  const script = await api(`/api/scripts/${encodeURIComponent(name)}`);
  const hideVoices = !settings.r18 && name.includes('_r18');
  const rows = [];
  let autoplay = false;

  const playFrom = index => {
    const next = rows.slice(index).find(r => r.message.voicePath);
    if (!next) { autoplay = false; return; }
    rows.forEach(r => r.el.classList.toggle('current', r === next));
    next.el.scrollIntoView({ block: 'center', behavior: 'smooth' });
    player.play(next.message.voicePath, next.button, () => { if (autoplay) playFrom(next.index + 1); });
  };

  const list = h('div', { class: 'transcript' }, script.messages.map((m, index) => {
    const button = m.voicePath && !hideVoices ? playButton(m.voicePath) : null;
    const commands = m.commands.filter(c => ['BG', 'BGM_PLAY', 'ACTOR', 'EV', 'STILL', 'MOVIE'].some(n => c.name.startsWith(n)));
    const el = h('div', { class: 'message' },
      button || h('span', { style: 'width:30px;flex:none' }),
      h('div', { class: 'speaker' }, m.speaker || ''),
      h('div', { class: 'text' }, m.text,
        commands.length ? h('div', { class: 'cmds' }, commands.map(c => `${c.name} ${c.args.join(', ')}`).join(' · ')) : null));
    rows.push({ index, message: m, el, button });
    return el;
  }));

  const voiced = script.messages.filter(m => m.voicePath).length;
  const auto = h('button', {}, 'Play voices from start');
  auto.addEventListener('click', () => { autoplay = true; playFrom(0); });
  const stop = h('button', {}, 'Stop');
  stop.addEventListener('click', () => { autoplay = false; player.stop(); });

  return h('div', {},
    h('p', {}, h('a', { href: 'javascript:history.back()' }, '← Back')),
    h('h1', {}, name),
    script.notes.length ? h('p', { class: 'muted' }, script.notes.join(' / ')) : null,
    h('div', { class: 'toolbar' },
      hideVoices ? null : h('a', { class: 'button primary', href: `#/play/${encodeURIComponent(name)}` }, 'Play scene'),
      h('span', { class: 'muted' }, `${script.messages.length} lines, ${voiced} voiced`),
      voiced && !hideVoices ? [auto, stop] : null,
      hideVoices ? h('span', { class: 'muted' }, 'Voices hidden while R18 is off.') : null),
    list);
}

async function play(name) {
  if (!settings.r18 && name.includes('_r18')) {
    return h('p', { class: 'empty' }, 'This scene is R18. Turn on R18 to play it.');
  }
  const script = await api(`/api/scripts/${encodeURIComponent(name)}`);
  const stage = new StagePlayer(script);
  activePlayer = stage;
  requestAnimationFrame(() => { if (activePlayer === stage) stage.start(); });
  return h('div', {},
    h('p', {},
      h('a', { href: `#/story/${encodeURIComponent(name)}` }, '← Transcript'),
      h('span', { class: 'muted small' }, `  ${name}${script.notes.length ? ' · ' + script.notes.join(' / ') : ''}`)),
    stage.element,
    h('p', { class: 'muted small' }, 'Click the stage or press → / Space for the next line, ← to go back, A for auto, R to replay the voice, F for fullscreen.'));
}

async function runes() {
  const list = await api('/api/runes');
  const saved = state.runes;
  const results = h('div');
  const render = () => {
    const entries = list.filter(r => matchesQuery(saved.q, r.name, r.description, r.setEffect, r.id) &&
      (!saved.rarity || String(r.rarity) === saved.rarity) &&
      (!saved.type || String(r.type) === saved.type));
    results.replaceChildren(progressiveGrid(entries, r => {
      const picture = img(r.image || r.icon, { class: 'thumb' });
      if (r.image) picture.addEventListener('click', () => lightbox.open(r.image));
      return h('div', { class: 'tile' },
        picture,
        h('span', { class: 'name', title: r.name }, r.name),
        h('span', { class: 'meta' }, h('span', { class: 'pill rarity' }, r.rarityName), h('span', { class: 'pill' }, `Slot ${r.type}`)),
        r.setEffect ? h('p', {}, `${r.setCount ? r.setCount + '-set: ' : ''}${r.setEffect}`) : null,
        r.description ? h('p', {}, r.description) : null);
    }, 'grid wide'));
  };
  render();
  const rarities = [...new Set(list.map(r => r.rarity))].sort().map(v => ({ value: v, label: list.find(r => r.rarity === v).rarityName }));
  const kinds = [...new Set(list.map(r => r.type))].sort((a, b) => a - b).map(v => ({ value: v, label: `Slot ${v}` }));
  return h('div', {},
    h('h1', {}, 'Runes'),
    filterBar(saved, [
      { key: 'q', label: 'Search name or effect' },
      { key: 'rarity', label: 'All rarities', options: rarities },
      { key: 'type', label: 'All slots', options: kinds },
    ], render),
    results);
}

async function items() {
  const list = await api('/api/items');
  const saved = state.items;
  const results = h('div');
  const render = () => {
    const entries = list.filter(i => matchesQuery(saved.q, i.name, i.reading, i.description, i.id) &&
      (!saved.type || i.type === saved.type));
    results.replaceChildren(progressiveGrid(entries, i =>
      h('div', { class: 'tile', title: i.id },
        img(i.icon, { class: 'thumb' }),
        h('span', { class: 'name', title: i.name }, i.name),
        h('span', { class: 'meta' }, h('span', { class: 'pill' }, i.type)),
        i.description ? h('p', {}, i.description) : null), 'grid wide'));
  };
  render();
  const kinds = [...new Set(list.map(i => i.type))].sort().map(t => ({ value: t, label: t }));
  return h('div', {},
    h('h1', {}, 'Items'),
    filterBar(saved, [
      { key: 'q', label: 'Search name or description' },
      { key: 'type', label: 'All types', options: kinds },
    ], render),
    results);
}

async function browse() {
  const saved = state.browse ??= { q: '', offset: 0 };
  const results = h('div');
  const load = async () => {
    if (!saved.q.trim()) {
      results.replaceChildren(h('p', { class: 'muted' }, 'Search every asset path in the catalog, for example “Image/Chr/XL uni_00319” or “bgm4”.'));
      return;
    }
    const page = await api(`/api/browse?q=${encodeURIComponent(saved.q)}&offset=${saved.offset}&limit=200`);
    const items = page.items.filter(i => settings.r18 || !i.r18);
    const prev = h('button', { disabled: saved.offset === 0 }, '← Previous');
    const next = h('button', { disabled: saved.offset + 200 >= page.total }, 'Next →');
    prev.addEventListener('click', () => { saved.offset = Math.max(0, saved.offset - 200); load(); });
    next.addEventListener('click', () => { saved.offset += 200; load(); });
    results.replaceChildren(
      h('table', {},
        h('thead', {}, h('tr', {}, h('th', {}, 'Path'), h('th', {}, 'Type'), h('th', {}, 'Category'), h('th', {}, 'Bundle'), h('th', {}, ''))),
        h('tbody', {}, items.map(i => {
          const isImage = i.type === 'Texture2D' || i.type === 'Sprite';
          const isText = i.type === 'TextAsset';
          return h('tr', {},
            h('td', {}, i.path, i.r18 ? ' ' : '', i.r18 ? h('span', { class: 'pill r18' }, 'R18') : null),
            h('td', {}, i.type),
            h('td', {}, i.category),
            h('td', { class: 'num muted small' }, `${(i.size / 1024).toFixed(0)} KiB${i.local ? ' · mirrored' : ''}`),
            h('td', {}, isImage ? h('a', { href: '#', onclick: e => { e.preventDefault(); lightbox.open(i.path); } }, 'View')
              : isText ? h('a', { href: assetUrl(i.path), target: '_blank' }, 'Open') : ''));
        }))),
      h('div', { class: 'pager' }, prev, next, h('span', { class: 'muted small' },
        `${saved.offset + 1}–${Math.min(saved.offset + 200, page.total)} of ${page.total.toLocaleString()}`)));
  };
  const input = h('input', { type: 'search', placeholder: 'Search asset paths (space-separated terms)', value: saved.q, style: 'min-width:420px' });
  input.addEventListener('input', debounce(() => { saved.q = input.value; saved.offset = 0; load(); }, 300));
  load();
  return h('div', {}, h('h1', {}, 'Browse'), h('div', { class: 'toolbar' }, input), results);
}

document.getElementById('lightbox').addEventListener('click', () => lightbox.close());
document.addEventListener('keydown', e => { if (e.key === 'Escape') lightbox.close(); });

const r18Toggle = document.getElementById('r18-toggle');
r18Toggle.checked = settings.r18;
r18Toggle.addEventListener('change', () => { settings.r18 = r18Toggle.checked; route(); });

window.addEventListener('hashchange', route);
route();
