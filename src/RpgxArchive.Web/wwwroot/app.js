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
  return controls.map(control => {
    let input;
    if (control.options) {
      input = h('select', { 'aria-label': control.label },
        h('option', { value: '' }, control.label),
        control.options.map(o => h('option', { value: o.value, selected: String(saved[control.key] ?? '') === String(o.value) }, o.label)));
      input.addEventListener('change', () => { saved[control.key] = input.value; onChange(); });
    } else {
      input = h('input', { type: 'search', placeholder: control.label, 'aria-label': control.label, value: saved[control.key] || '' });
      input.addEventListener('input', debounce(() => { saved[control.key] = input.value; onChange(); }));
    }
    return input;
  });
}

function pageHead(title, subtitle, ...controls) {
  return h('div', { class: 'page-head' },
    h('div', {}, h('h1', {}, title), subtitle),
    controls.flat().length ? h('div', { class: 'controls' }, controls) : null);
}

function backLink(href, label) {
  return h('a', { class: 'back', href }, '← ', label);
}

function badge(text, className = '') {
  return h('span', { class: `badge ${className}`.trim() }, text);
}

function toggleFilters(groups, saved, base, onChange) {
  saved.selected ??= {};
  const matches = (entry, group) => {
    const chosen = saved.selected[group.key];
    return !chosen?.size || group.values(entry).some(v => chosen.has(v));
  };
  const container = h('div', { class: 'filters' });
  const toggle = h('button', { class: 'filters-toggle', 'aria-expanded': 'false' });
  const clear = h('button', { class: 'ghost sm' }, 'Clear');
  clear.addEventListener('click', () => { saved.selected = {}; onChange(); });
  toggle.addEventListener('click', () => {
    saved.filtersOpen = !saved.filtersOpen;
    container.classList.toggle('collapsed', !saved.filtersOpen);
    toggle.setAttribute('aria-expanded', String(!!saved.filtersOpen));
  });
  container.classList.toggle('collapsed', !saved.filtersOpen);

  const apply = entries => entries.filter(e => groups.every(g => matches(e, g)));
  const draw = entries => {
    const active = Object.values(saved.selected).reduce((n, set) => n + set.size, 0);
    toggle.textContent = active ? `Filters · ${active}` : 'Filters';
    container.replaceChildren(...groups.map(group => {
      const others = entries.filter(e => groups.every(g => g === group || matches(e, g)));
      const counts = new Map();
      for (const e of others) for (const v of group.values(e)) counts.set(v, (counts.get(v) || 0) + 1);
      for (const v of saved.selected[group.key] ?? []) if (!counts.has(v)) counts.set(v, 0);
      const options = [...counts.keys()].sort(group.order ?? ((a, b) => counts.get(b) - counts.get(a) || a.localeCompare(b)));
      if (options.length < 2 && !saved.selected[group.key]?.size) return null;
      return h('div', { class: 'filter', role: 'group', 'aria-label': group.label },
        h('span', { class: 'filter-label' }, group.label),
        options.map(value => {
          const on = !!saved.selected[group.key]?.has(value);
          const button = h('button', { 'aria-pressed': String(on) }, value, h('span', { class: 'count' }, counts.get(value)));
          button.addEventListener('click', () => {
            const set = saved.selected[group.key] ??= new Set();
            if (on) set.delete(value); else set.add(value);
            onChange();
          });
          return button;
        }));
    }).filter(Boolean), active ? clear : '');
  };
  return { container, toggle, apply, draw };
}

async function home() {
  const s = await api('/api/summary');
  const stat = (label, value, href) => h('a', { class: 'stat', href }, h('b', {}, value.toLocaleString()), h('span', { class: 'muted' }, label));
  return h('div', {},
    pageHead('RPGX Archive', h('p', {},
      `${s.assets.toLocaleString()} assets in ${s.bundles.toLocaleString()} bundles (${(s.size / 2 ** 30).toFixed(2)} GiB). `,
      s.offline ? 'Offline: only mirrored files are available.' : 'Files are fetched and cached the first time they are opened.')),
    h('div', { class: 'stats' },
      stat('Units', s.units, '#/units'),
      stat('Arena cards', s.cards, '#/cards'),
      stat('Library stories', s.stories, '#/stories'),
      stat('Runes', s.runes, '#/runes'),
      stat('Items', s.items, '#/items')),
    s.tablesUpdated ? h('p', { class: 'muted small' }, `Game data exported ${new Date(s.tablesUpdated).toLocaleString()}`) : null);
}

const UNIT_FILTERS = [
  { key: 'rarity', label: 'Rarity', values: u => [u.rarityName], order: (a, b) => RARITY_ORDER.indexOf(a) - RARITY_ORDER.indexOf(b) },
  { key: 'element', label: 'Element', values: u => [u.elementName] },
  { key: 'trait', label: 'Trait', values: u => u.traits.length ? u.traits : ['None'] },
  { key: 'availability', label: 'Availability', values: u => [u.availability] },
  { key: 'theme', label: 'Theme', values: u => u.themes.length ? u.themes : ['None'] },
  { key: 'year', label: 'Released', values: u => [u.year ? String(u.year) : 'Unknown'], order: (a, b) => b.localeCompare(a) },
  { key: 'extra', label: 'Extras', values: u => [u.hasSkin && 'Live2D skin', u.hasAnimatedScene && 'Animated scene'].filter(Boolean) },
];
const RARITY_ORDER = ['LR', 'UR', 'SR', 'HR', 'R', 'N'];

const thumbUrl = path => '/thumb/' + path.split('/').map(encodeURIComponent).join('/');

function unitCard(u) {
  const source = u.portrait ? thumbUrl(u.portrait) : u.icon ? assetUrl(u.icon) : null;
  const picture = source ? h('img', { loading: 'lazy', decoding: 'async', alt: '', src: source }) : null;
  if (u.portrait && u.icon) picture.onerror = () => { picture.onerror = null; picture.src = assetUrl(u.icon); };
  return h('a', { class: 'card', href: `#/units/${u.id}` },
    h('div', { class: 'card-art' }, picture, h('span', { class: `bar r-${u.rarityName}` })),
    h('div', { class: 'card-body' },
      h('span', { class: 'name', title: u.romaji ? `${u.name} · ${u.romaji}` : u.name }, u.name),
      h('span', { class: 'sub', title: u.title }, u.title || '\u00a0'),
      h('span', { class: 'badges' }, badge(u.rarityName, `rarity-${u.rarityName}`), badge(u.elementName, 'outline'),
        u.availability === 'Limited' ? badge('Limited', 'outline') : null)));
}

async function units() {
  const list = await api('/api/units');
  const saved = state.units;
  const results = h('div');
  const count = h('p');
  let filters;
  const render = () => {
    const base = list.filter(u => matchesQuery(saved.q, u.name, u.romaji, u.title, u.id, ...u.traits, ...u.themes));
    const entries = filters.apply(base);
    if (saved.sort === 'released') entries.sort((a, b) => (b.released || '').localeCompare(a.released || ''));
    if (saved.sort === 'rarity') entries.sort((a, b) => b.rarity - a.rarity || (b.released || '').localeCompare(a.released || ''));
    count.textContent = `${entries.length} of ${list.length} units`;
    filters.draw(base);
    results.replaceChildren(progressiveGrid(entries, unitCard));
  };
  filters = toggleFilters(UNIT_FILTERS, saved, list, render);
  render();
  return h('div', {},
    pageHead('Units', count,
      filterBar(saved, [
        { key: 'q', label: 'Search name (kana or romaji), title, trait' },
        { key: 'sort', label: 'Sort by id', options: [{ value: 'released', label: 'Newest first' }, { value: 'rarity', label: 'Rarity' }] },
      ], render),
      filters.toggle),
    filters.container,
    results);
}

function artLabel(i) {
  const number = i.path.match(/_(\d+)\.png$/)?.[1];
  return [i.folder, number, i.r18 ? 'R18' : null].filter(Boolean).join(' ');
}

function artViewer(images) {
  const main = images.filter(visibleR18);
  const frame = h('div', { class: 'art-frame' });
  if (!main.length) {
    frame.append(h('div', { class: 'empty' }, 'No art'));
    return h('section', { class: 'art-col' }, frame);
  }
  const picture = h('img', { alt: '', decoding: 'async', src: assetUrl(main[0].path) });
  picture.dataset.path = main[0].path;
  picture.addEventListener('click', () => lightbox.open(picture.dataset.path));
  frame.append(picture);
  const choices = main.filter(i => ['XL', 'L', 'LDiff', 'M'].includes(i.folder));
  const buttons = choices.map((i, index) => {
    const button = h('button', { class: 'sm', 'aria-pressed': String(index === 0) }, artLabel(i));
    button.addEventListener('click', () => {
      picture.src = assetUrl(i.path);
      picture.dataset.path = i.path;
      buttons.forEach(b => b.setAttribute('aria-pressed', String(b === button)));
    });
    return button;
  });
  return h('section', { class: 'art-col' }, frame, buttons.length > 1 ? h('div', { class: 'strip filter' }, buttons) : null);
}

function gallery(images) {
  const visible = images.filter(visibleR18);
  return h('details', { class: 'section' },
    h('summary', {}, 'All images ', h('span', { class: 'muted' }, visible.length)),
    h('div', { class: 'gallery' }, visible.map(i => {
      const path = i.path ?? i;
      const picture = img(path);
      picture.addEventListener('click', () => lightbox.open(path));
      return h('figure', {}, picture, h('figcaption', {}, path.split('/').slice(-2).join('/')));
    })));
}

function skillBlock(skill) {
  return h('div', { class: 'skill' },
    h('div', { class: 'head' },
      h('b', {}, skill.name),
      skill.useSp ? badge(`SP ${skill.useSp}`) : null,
      skill.levels > 1 ? badge(`Lv ${skill.levels}`, 'outline') : null,
      skill.cutIn ? badge('Cut-in', 'outline') : null),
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
    h('div', { class: 'table-wrap' }, h('table', {},
      h('thead', {}, h('tr', {}, h('th', {}, ''), stats.map(([k]) => h('th', {}, k.toUpperCase())))),
      h('tbody', {},
        h('tr', {}, h('th', {}, 'Lv 1'), stats.map(([, v]) => h('td', { class: 'num' }, v[0]))),
        h('tr', {}, h('th', {}, 'Max'), stats.map(([, v]) => h('td', { class: 'num' }, v[1])))))),
    form.leaderSkill ? h('div', {}, h('h3', {}, 'Leader skill'),
      skillBlock({ name: form.leaderSkill.name, detail: form.leaderSkill.detail })) : null,
    h('h3', {}, 'Skills'),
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
        h('div', { class: 'label' }, v.label, v.r18 ? badge('R18', 'r18') : null,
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
        h('div', { class: 'muted small' }, s.script, s.trust ? ` · trust ${s.trust}` : ''),
        h('div', { class: 'scene-actions' },
          h('a', { class: 'button', href: `#/play/${encodeURIComponent(s.script)}` }, '▶ Play'),
          s.spineScript && s.spineScript !== s.script
            ? h('a', { class: 'button', href: `#/play/${encodeURIComponent(s.spineScript)}` }, '▶ Animated') : null)));
  }));
}

function section(title, body, open = true) {
  return h('details', { class: 'section', open }, h('summary', {}, title), body);
}

async function unit(id) {
  const u = await api(`/api/units/${id}`);
  const summary = (await api('/api/units')).find(x => x.id === u.id);
  return h('div', {},
    backLink('#/units', 'Units'),
    h('div', { class: 'detail' },
      artViewer(u.images),
      h('section', {},
        h('div', { class: 'title-block' },
          h('h1', {}, u.name),
          u.romaji ? h('div', { class: 'kana', title: 'Romanized from the game text' }, u.romaji) : null,
          u.title ? h('div', { class: 'kana' }, u.title) : null,
          h('div', { class: 'badges' },
            summary ? badge(summary.rarityName, `rarity-${summary.rarityName}`) : null,
            badge(u.elementName),
            u.availability && u.availability !== 'Unknown' ? badge(u.availability, 'outline') : null,
            (u.traits || []).map(t => badge(t, 'outline')),
            (u.themes || []).map(t => badge(t, 'outline')))),
        h('dl', { class: 'facts' },
          h('dt', {}, 'Voice'), h('dd', {}, u.voiceActor || '—'),
          h('dt', {}, 'Illustrator'), h('dd', {}, u.illustrator || '—'),
          h('dt', {}, 'Released'), h('dd', {}, u.released || '—'),
          h('dt', {}, 'Id'), h('dd', {}, u.id)),
        u.profile ? h('div', { class: 'prose' }, u.profile) : null,
        h('h2', {}, 'Forms'),
        tabs(u.forms.map((f, i) => [`${f.rarityName}${i ? ` +${f.evolution}` : ''}`, () => formPanel(f)])))),
    u.versions?.length ? section(h('span', {}, 'Other versions ', h('span', { class: 'muted' }, u.versions.length)),
      h('div', { class: 'grid' }, u.versions.map(unitCard))) : null,
    section(h('span', {}, 'Scenes ', h('span', { class: 'muted' }, u.scenes.length)), sceneList(u.scenes)),
    section(h('span', {}, 'Voices ', h('span', { class: 'muted' }, u.voices.filter(visibleR18).length)), voiceList(u.voices), false),
    gallery(u.images));
}

async function cards() {
  const list = await api('/api/cards');
  const saved = state.cards;
  const results = h('div');
  const count = h('p');
  const render = () => {
    const entries = list.filter(c => matchesQuery(saved.q, c.name, c.title, c.id, c.illustrator, c.voiceActor) &&
      (!saved.rarity || String(c.rarity) === saved.rarity));
    count.textContent = settings.r18 ? `${entries.length} of ${list.length} cards` : 'Arena card art is R18; turn on R18 to see it.';
    results.replaceChildren(progressiveGrid(entries, c =>
      h('a', { class: 'card', href: `#/cards/${c.id}` },
        h('div', { class: 'card-art' }, settings.r18 ? img(c.icon) : null, h('span', { class: `bar r-${c.rarityName}` })),
        h('div', { class: 'card-body' },
          h('span', { class: 'name', title: c.name }, c.name),
          h('span', { class: 'sub', title: c.title }, c.title || '\u00a0'),
          h('span', { class: 'badges' }, badge(c.rarityName, `rarity-${c.rarityName}`), badge(c.id, 'outline'))))));
  };
  render();
  const rarities = [...new Set(list.map(c => c.rarity))].sort().map(r => ({ value: r, label: list.find(c => c.rarity === r).rarityName }));
  return h('div', {},
    pageHead('Arena cards', count, filterBar(saved, [
      { key: 'q', label: 'Search name, illustrator, voice' },
      { key: 'rarity', label: 'All rarities', options: rarities },
    ], render)),
    results);
}

async function card(id) {
  const c = await api(`/api/cards/${id}`);
  const images = c.images.map(p => ({ path: p, folder: p.split('/').at(-2), r18: true }));
  return h('div', {},
    backLink('#/cards', 'Arena cards'),
    h('div', { class: 'detail' },
      artViewer(images),
      h('section', {},
        h('div', { class: 'title-block' },
          h('h1', {}, c.name),
          c.title ? h('div', { class: 'kana' }, c.title) : null,
          h('div', { class: 'badges' }, badge(c.rarityName, `rarity-${c.rarityName}`))),
        h('dl', { class: 'facts' },
          h('dt', {}, 'Voice'), h('dd', {}, c.voiceActor || '—'),
          h('dt', {}, 'Illustrator'), h('dd', {}, c.illustrator || '—'),
          h('dt', {}, 'Union'), h('dd', {}, c.union),
          h('dt', {}, 'Id'), h('dd', {}, c.id)),
        h('h2', {}, 'Scenes'),
        settings.r18 ? sceneList(c.scenes) : h('p', { class: 'muted' }, 'Hidden while R18 is off.'),
        c.schedules.length ? h('div', {}, h('h2', {}, 'Sale periods'),
          h('table', {}, h('tbody', {}, c.schedules.map(s => h('tr', {}, h('td', {}, s.start), h('td', {}, s.end)))))) : null)),
    gallery(images));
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
    pageHead('Stories', h('p', {}, `${list.length} story arcs`), filterBar(saved, [
      { key: 'q', label: 'Search titles' },
      { key: 'type', label: 'Type', options: types.map(([value, label]) => ({ value, label })) },
      { key: 'order', label: 'Newest first', options: [{ value: 'asc', label: 'Oldest first' }] },
    ], render)),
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
    backLink('javascript:history.back()', 'Back'),
    pageHead(name, script.notes.length ? h('p', {}, script.notes.join(' / ')) : null),
    h('div', { class: 'toolbar' },
      hideVoices ? null : h('a', { class: 'button primary', href: `#/play/${encodeURIComponent(script.staticVersion || name)}` }, 'Play scene'),
      hideVoices || !script.animatedVersion ? null : h('a', { class: 'button', href: `#/play/${encodeURIComponent(script.animatedVersion)}` }, 'Play animated'),
      h('span', { class: 'muted' }, `${script.messages.length} lines, ${voiced} voiced`),
      voiced && !hideVoices ? [auto, stop] : null,
      hideVoices ? h('span', { class: 'muted' }, 'Voices hidden while R18 is off.') : null),
    list);
}

async function play(target) {
  const [name, query] = target.split('?');
  const startAt = Number(new URLSearchParams(query || '').get('at')) || 0;
  if (!settings.r18 && name.includes('_r18')) {
    return h('p', { class: 'empty' }, 'This scene is R18. Turn on R18 to play it.');
  }
  const script = await api(`/api/scripts/${encodeURIComponent(name)}`);
  const stage = new StagePlayer(script);
  activePlayer = stage;
  requestAnimationFrame(() => {
    if (activePlayer !== stage) return;
    stage.start();
    if (startAt) stage.jump(startAt);
  });
  const animated = script.animatedVersion && name.toLowerCase() === script.animatedVersion.toLowerCase();
  const switchTo = other => () => { location.hash = `#/play/${encodeURIComponent(other)}?at=${stage.index}`; };
  const versionSwitch = script.animatedVersion && script.staticVersion
    ? h('div', { class: 'version-switch', role: 'group', 'aria-label': 'Scene version' },
      h('button', { 'aria-pressed': String(!animated), onclick: animated ? switchTo(script.staticVersion) : null }, 'Static CG'),
      h('button', { 'aria-pressed': String(!!animated), onclick: animated ? null : switchTo(script.animatedVersion) }, 'Animated'))
    : null;
  return h('div', {},
    h('div', { class: 'toolbar' },
      backLink(`#/story/${encodeURIComponent(name)}`, 'Transcript'),
      h('span', { class: 'muted small', style: 'margin-bottom:14px;flex:1;min-width:0' }, `${name}${script.notes.length ? ' · ' + script.notes.join(' / ') : ''}`),
      versionSwitch ? h('div', { style: 'margin-bottom:14px' }, versionSwitch) : null),
    stage.element,
    h('p', { class: 'muted small' }, 'Click the stage or press → / Space for the next line, ← to go back, A for auto, R to replay the voice, H to hide the text, F for fullscreen.'));
}

async function runes() {
  const list = await api('/api/runes');
  const saved = state.runes;
  const results = h('div');
  const count = h('p');
  const render = () => {
    const entries = list.filter(r => matchesQuery(saved.q, r.name, r.description, r.setEffect, r.id) &&
      (!saved.rarity || String(r.rarity) === saved.rarity) &&
      (!saved.type || String(r.type) === saved.type));
    count.textContent = `${entries.length} of ${list.length} runes`;
    results.replaceChildren(progressiveGrid(entries, r => {
      const picture = img(r.image || r.icon, { class: r.image ? 'zoom' : '' });
      if (r.image) picture.addEventListener('click', () => lightbox.open(r.image));
      return h('div', { class: 'item' },
        picture,
        h('div', { class: 'body' },
          h('span', { class: 'name' }, r.name),
          h('span', { class: 'badges' }, badge(r.rarityName, `rarity-${r.rarityName}`), badge(`Slot ${r.type}`, 'outline')),
          r.setEffect ? h('p', {}, `${r.setCount ? r.setCount + '-set: ' : ''}${r.setEffect}`) : null,
          r.description ? h('p', {}, r.description) : null));
    }, 'grid wide'));
  };
  render();
  const rarities = [...new Set(list.map(r => r.rarity))].sort().map(v => ({ value: v, label: list.find(r => r.rarity === v).rarityName }));
  const kinds = [...new Set(list.map(r => r.type))].sort((a, b) => a - b).map(v => ({ value: v, label: `Slot ${v}` }));
  return h('div', {},
    pageHead('Runes', count, filterBar(saved, [
      { key: 'q', label: 'Search name or effect' },
      { key: 'rarity', label: 'All rarities', options: rarities },
      { key: 'type', label: 'All slots', options: kinds },
    ], render)),
    results);
}

async function items() {
  const list = await api('/api/items');
  const saved = state.items;
  const results = h('div');
  const count = h('p');
  const render = () => {
    const entries = list.filter(i => matchesQuery(saved.q, i.name, i.reading, i.description, i.id) &&
      (!saved.type || i.type === saved.type));
    count.textContent = `${entries.length} of ${list.length} items`;
    results.replaceChildren(progressiveGrid(entries, i =>
      h('div', { class: 'item', title: i.id },
        img(i.icon),
        h('div', { class: 'body' },
          h('span', { class: 'name' }, i.name),
          h('span', { class: 'badges' }, badge(i.type, 'outline')),
          i.description ? h('p', {}, i.description) : null)), 'grid wide'));
  };
  render();
  const kinds = [...new Set(list.map(i => i.type))].sort().map(t => ({ value: t, label: t }));
  return h('div', {},
    pageHead('Items', count, filterBar(saved, [
      { key: 'q', label: 'Search name or description' },
      { key: 'type', label: 'All types', options: kinds },
    ], render)),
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
      h('div', { class: 'table-wrap' }, h('table', {},
        h('thead', {}, h('tr', {}, h('th', {}, 'Path'), h('th', {}, 'Type'), h('th', {}, 'Category'), h('th', {}, 'Bundle'), h('th', {}, ''))),
        h('tbody', {}, items.map(i => {
          const isImage = i.type === 'Texture2D' || i.type === 'Sprite';
          const isText = i.type === 'TextAsset';
          return h('tr', {},
            h('td', { style: 'overflow-wrap:anywhere' }, i.path, i.r18 ? ' ' : '', i.r18 ? badge('R18', 'r18') : null),
            h('td', {}, i.type),
            h('td', {}, i.category),
            h('td', { class: 'num muted small' }, `${(i.size / 1024).toFixed(0)} KiB${i.local ? ' · mirrored' : ''}`),
            h('td', {}, isImage ? h('a', { href: '#', onclick: e => { e.preventDefault(); lightbox.open(i.path); } }, 'View')
              : isText ? h('a', { href: assetUrl(i.path), target: '_blank' }, 'Open') : ''));
        })))),
      h('div', { class: 'pager' }, prev, next, h('span', { class: 'muted small' },
        `${saved.offset + 1}–${Math.min(saved.offset + 200, page.total)} of ${page.total.toLocaleString()}`)));
  };
  const input = h('input', { type: 'search', placeholder: 'Search asset paths', 'aria-label': 'Search asset paths', value: saved.q });
  input.addEventListener('input', debounce(() => { saved.q = input.value; saved.offset = 0; load(); }, 300));
  load();
  return h('div', {}, pageHead('Browse', h('p', {}, 'Every asset path in the catalog'), input), results);
}

document.getElementById('lightbox').addEventListener('click', () => lightbox.close());
document.addEventListener('keydown', e => { if (e.key === 'Escape') lightbox.close(); });

const r18Toggle = document.getElementById('r18-toggle');
r18Toggle.checked = settings.r18;
r18Toggle.addEventListener('change', () => { settings.r18 = r18Toggle.checked; route(); });

window.addEventListener('hashchange', route);
route();
