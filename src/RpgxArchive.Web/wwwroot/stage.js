const STAGE_WIDTH = 1280;
const STAGE_HEIGHT = 720;
const ACTOR_X = { LEFT: 320, CENTER: 640, RIGHT: 960 };
const SPINE_PANEL = { x: -740, y: -576, width: 1480, height: 1152 };
const COLORS = { white: '#fff', black: '#000' };
const scriptLoads = {};

function loadScript(src) {
  scriptLoads[src] ??= new Promise((resolve, reject) => {
    const tag = document.createElement('script');
    tag.src = src;
    tag.onload = resolve;
    tag.onerror = () => reject(new Error(`Could not load ${src}`));
    document.head.append(tag);
  });
  return scriptLoads[src];
}

const stageUrl = (kind, name) => `/stage/${kind}/${encodeURIComponent(name)}`;
const rawUrl = path => '/raw/' + path.split('/').map(encodeURIComponent).join('/');

function args(command) {
  return command.args.map(a => a.trim());
}

function emptyState() {
  return { scene: null, lastBg: null, actors: {}, order: [], spine: null, bgm: null };
}

function applyCommand(state, command, effects) {
  const a = args(command);
  switch (command.name) {
    case 'BG':
      state.scene = COLORS[a[0]] ? { kind: 'color', name: a[0] } : { kind: 'bg', name: a[0] };
      state.lastBg = state.scene;
      break;
    case 'BG_OUT':
      state.scene = null;
      state.lastBg = null;
      state.spine = null;
      break;
    case 'EV':
      state.scene = { kind: 'ev', name: a[0] };
      break;
    case 'EV_OUT':
      state.scene = state.lastBg;
      break;
    case 'ACTOR': {
      const slot = a[0];
      state.actors[slot] = { name: a[1], pos: a[3] || a[2] || 'CENTER' };
      state.order = [...state.order.filter(s => s !== slot), slot];
      break;
    }
    case 'ACTOR_OUT':
      delete state.actors[a[0]];
      state.order = state.order.filter(s => s !== a[0]);
      break;
    case 'ACTOR_FRONT':
      state.order = [...state.order.filter(s => s !== a[0]), a[0]];
      break;
    case 'ACTOR_BACK':
      state.order = [a[0], ...state.order.filter(s => s !== a[0])];
      break;
    case 'BGM_PLAY':
      state.bgm = a[0];
      break;
    case 'BGM_STOP':
      state.bgm = null;
      break;
    case 'SPINE':
      state.spine = /OUT/i.test(a[1] || '') ? null : { name: a[0], clip: state.spine?.name === a[0] ? state.spine.clip : null };
      break;
    case 'SPINE_ANIMATOR':
      if (state.spine) state.spine = { ...state.spine, clip: a[0] };
      break;
    case 'SE_PLAY':
      effects?.push({ type: 'se', name: a[0] });
      break;
    case 'EFFECT_QUAKE':
      effects?.push({ type: 'quake', duration: Number(a[2]) || 500 });
      break;
    case 'EFFECT_FLASH':
      effects?.push({ type: 'flash', color: (a[0] || 'white').toLowerCase(), duration: Number(a[1]) || 1000 });
      break;
  }
}

function artFrame(skeleton) {
  const measure = skip => {
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    const vertices = [];
    for (const slot of skeleton.drawOrder) {
      const attachment = slot.attachment;
      if (!attachment || skip(slot.data.name)) continue;
      let count = 0;
      if (attachment instanceof spine.RegionAttachment) {
        count = 8;
        vertices.length = count;
        attachment.computeWorldVertices(slot.bone, vertices, 0, 2);
      } else if (attachment instanceof spine.MeshAttachment) {
        count = attachment.worldVerticesLength;
        vertices.length = count;
        attachment.computeWorldVertices(slot, 0, count, vertices, 0, 2);
      }
      for (let i = 0; i < count; i += 2) {
        minX = Math.min(minX, vertices[i]);
        maxX = Math.max(maxX, vertices[i]);
        minY = Math.min(minY, vertices[i + 1]);
        maxY = Math.max(maxY, vertices[i + 1]);
      }
    }
    return maxX > minX ? { x: minX, y: minY, width: maxX - minX, height: maxY - minY } : null;
  };
  const background = measure(name => !/(^|_)(bg|background)(_|$)/i.test(name));
  const fitsPanel = background && background.width > 1200 && background.width < 1700 && background.height > 900 && background.height < 1300;
  return fitsPanel ? background : { ...SPINE_PANEL };
}

class SpineLayer {
  constructor(container) {
    this.container = container;
    this.cache = new Map();
    this.current = null;
    this.token = 0;
  }

  async ensureContext() {
    await loadScript('/vendor/spine-webgl.js');
    await loadScript('/spine-binary.js');
    if (this.context) return;
    this.canvas = h('canvas', { class: 'spine-canvas' });
    this.container.append(this.canvas);
    this.context = new spine.webgl.ManagedWebGLRenderingContext(this.canvas, { alpha: true, premultipliedAlpha: true });
    this.context.gl.pixelStorei(this.context.gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true);
    this.renderer = new spine.webgl.SceneRenderer(this.canvas, this.context, true);
    this.last = performance.now();
    const loop = time => {
      if (this.disposed) return;
      this.render(time);
      this.frame = requestAnimationFrame(loop);
    };
    this.frame = requestAnimationFrame(loop);
  }

  async scene(name) {
    if (!this.cache.has(name)) {
      this.cache.set(name, (async () => {
        const info = await api(`/api/spine/${encodeURIComponent(name)}`);
        const atlasText = await fetch(rawUrl(info.atlas)).then(r => r.text());
        const textures = {};
        await Promise.all(Object.entries(info.pages).map(async ([page, path]) => {
          const image = new Image();
          image.src = assetUrl(path);
          await image.decode();
          textures[page] = new spine.webgl.GLTexture(this.context, image);
        }));
        const atlas = new spine.TextureAtlas(atlasText, page => textures[page]);
        return { info, atlas, skeletons: new Map() };
      })());
    }
    return this.cache.get(name);
  }

  async skeletonData(scene, index) {
    if (!scene.skeletons.has(index)) {
      scene.skeletons.set(index, (async () => {
        const bytes = new Uint8Array(await fetch(rawUrl(scene.info.skeletons[index])).then(r => r.arrayBuffer()));
        return new SkeletonBinary36(new spine.AtlasAttachmentLoader(scene.atlas)).readSkeletonData(bytes);
      })());
    }
    return scene.skeletons.get(index);
  }

  async show(target) {
    const key = target ? `${target.name}|${target.clip}` : null;
    if (key === this.key) return;
    this.key = key;
    const token = ++this.token;
    if (!target) {
      this.current = null;
      this.container.classList.remove('shown');
      return;
    }
    try {
      await this.ensureContext();
      const scene = await this.scene(target.name);
      const count = scene.info.skeletons.length;
      const number = Number(target.clip?.match(/(\d+)\s*$/)?.[1]);
      let index = count > 1 && number >= 1 && number <= count ? number - 1 : 0;
      let data = await this.skeletonData(scene, index);
      if (token !== this.token) return;
      const skeleton = new spine.Skeleton(data);
      const state = new spine.AnimationState(new spine.AnimationStateData(data));
      const names = data.animations.map(a => a.name);
      const wanted = names.find(n => n.toLowerCase() === (target.clip || '').toLowerCase())
        ?? names.find(n => /idle|loop|wait/i.test(n)) ?? names[0];
      if (wanted) state.setAnimation(0, wanted, true);
      state.apply(skeleton);
      skeleton.updateWorldTransform();
      skeleton.setToSetupPose();
      skeleton.updateWorldTransform();
      const frame = artFrame(skeleton);
      state.apply(skeleton);
      skeleton.updateWorldTransform();
      this.current = { skeleton, state, frame };
      this.container.classList.add('shown');
    } catch (error) {
      console.error(error);
      if (token === this.token) this.container.classList.remove('shown');
    }
  }

  render(time) {
    const delta = Math.min(0.1, (time - this.last) / 1000);
    this.last = time;
    const ratio = window.devicePixelRatio || 1;
    const width = Math.max(1, Math.round(this.container.clientWidth * ratio));
    const height = Math.max(1, Math.round(this.container.clientHeight * ratio));
    if (this.canvas.width !== width || this.canvas.height !== height) {
      this.canvas.width = width;
      this.canvas.height = height;
    }
    const gl = this.context.gl;
    gl.viewport(0, 0, width, height);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    if (!this.current) return;
    const { skeleton, state, frame } = this.current;
    state.update(delta);
    state.apply(skeleton);
    skeleton.updateWorldTransform();
    const camera = this.renderer.camera;
    camera.setViewport(width, height);
    camera.position.x = frame.x + frame.width / 2;
    camera.position.y = frame.y + frame.height / 2;
    camera.zoom = Math.min(frame.width / width, frame.height / height);
    this.renderer.begin();
    this.renderer.drawSkeleton(skeleton, true);
    this.renderer.end();
  }

  dispose() {
    this.disposed = true;
    cancelAnimationFrame(this.frame);
  }
}

class StagePlayer {
  constructor(script) {
    this.script = script;
    this.messages = script.messages;
    this.index = -1;
    this.state = emptyState();
    this.auto = false;
    this.bgmVolume = Number(localStorage.getItem('stage-bgm') ?? 0.5);

    this.sceneLayer = h('div', { class: 'stage-scene' });
    this.spineLayer = h('div', { class: 'stage-spine' });
    this.actorLayer = h('div', { class: 'stage-actors' });
    this.flash = h('div', { class: 'stage-flash' });
    this.speaker = h('div', { class: 'stage-speaker' });
    this.text = h('div', { class: 'stage-text' });
    this.box = h('div', { class: 'stage-box' }, this.speaker, this.text);
    this.canvas = h('div', { class: 'stage-canvas' }, this.sceneLayer, this.spineLayer, this.actorLayer, this.box, this.flash);
    this.frame = h('div', { class: 'stage', onclick: () => (this.uiHidden ? this.toggleUi() : this.next()) }, this.canvas);
    this.spine = new SpineLayer(this.spineLayer);
    this.actorEls = new Map();

    this.voice = new Audio();
    this.voice.addEventListener('ended', () => this.scheduleAuto());
    this.bgm = new Audio();
    this.bgm.loop = true;
    this.bgm.volume = this.bgmVolume;

    this.counter = h('span', { class: 'muted small' });
    this.autoButton = h('button', { onclick: () => this.toggleAuto() }, 'Auto');
    const volume = h('input', { type: 'range', min: 0, max: 1, step: 0.05, value: this.bgmVolume, title: 'Music volume' });
    volume.addEventListener('input', () => {
      this.bgmVolume = Number(volume.value);
      this.bgm.volume = this.bgmVolume;
      localStorage.setItem('stage-bgm', String(this.bgmVolume));
    });
    this.seek = h('input', { type: 'range', min: 0, max: Math.max(0, this.messages.length - 1), value: 0, class: 'stage-seek' });
    this.seek.addEventListener('change', () => this.jump(Number(this.seek.value)));

    this.controls = h('div', { class: 'toolbar stage-controls' },
      h('button', { onclick: () => this.jump(this.index - 1), title: 'Previous line (←)' }, '◀'),
      h('button', { onclick: () => this.next(), title: 'Next line (→ or Space)' }, '▶'),
      this.autoButton,
      h('button', { onclick: () => this.replayVoice(), title: 'Replay voice (R)' }, 'Voice ↺'),
      h('button', { onclick: () => this.toggleUi(), title: 'Hide or show the text box (H)' }, 'Hide text'),
      this.seek,
      this.counter,
      h('label', { class: 'muted small' }, 'Music ', volume),
      h('button', { onclick: () => this.fullscreen(), title: 'Fullscreen (F)' }, '⛶'));

    this.onKey = event => {
      if (event.target.closest?.('input, select, textarea')) return;
      if (event.key === 'ArrowRight' || event.key === ' ' || event.key === 'Enter') { event.preventDefault(); this.next(); }
      else if (event.key === 'ArrowLeft') { event.preventDefault(); this.jump(this.index - 1); }
      else if (event.key === 'a') this.toggleAuto();
      else if (event.key === 'r') this.replayVoice();
      else if (event.key === 'f') this.fullscreen();
      else if (event.key === 'h') this.toggleUi();
      else if (event.key === 'Escape' && this.uiHidden) this.toggleUi();
    };
    document.addEventListener('keydown', this.onKey);
    this.resizeObserver = new ResizeObserver(() => this.layout());
    this.resizeObserver.observe(this.frame);

    this.element = h('div', { class: 'stage-wrap' }, this.frame, this.controls);
  }

  layout() {
    const scale = Math.min(this.frame.clientWidth / STAGE_WIDTH, this.frame.clientHeight / STAGE_HEIGHT);
    this.canvas.style.transform = `translate(-50%, -50%) scale(${scale})`;
  }

  start() {
    this.layout();
    this.jump(0);
  }

  next() {
    if (this.index >= this.messages.length - 1) {
      this.auto = false;
      this.autoButton.classList.remove('active');
      return;
    }
    const effects = [];
    for (const command of this.messages[this.index + 1].commands) applyCommand(this.state, command, effects);
    this.index++;
    this.render(effects, true);
  }

  jump(index) {
    index = Math.max(0, Math.min(this.messages.length - 1, index));
    this.state = emptyState();
    for (let i = 0; i <= index; i++) {
      for (const command of this.messages[i].commands) applyCommand(this.state, command, null);
    }
    this.index = index;
    this.render([], true);
  }

  render(effects, playVoice) {
    const message = this.messages[this.index];
    this.renderScene();
    this.renderActors();
    this.spine.show(this.state.spine);
    this.renderBgm();
    this.speaker.textContent = message.speaker || '';
    this.text.textContent = message.text || '';
    this.box.classList.toggle('hidden', !message.text);
    this.counter.textContent = `${this.index + 1} / ${this.messages.length}`;
    this.seek.value = String(this.index);
    for (const effect of effects) this.effect(effect);
    clearTimeout(this.autoTimer);
    this.voice.pause();
    if (playVoice && message.voicePath) {
      this.voice.src = voiceUrl(message.voicePath);
      this.voice.play().catch(() => this.scheduleAuto());
    } else {
      this.scheduleAuto();
    }
    this.preload(this.index + 1, 4);
  }

  renderScene() {
    const scene = this.state.scene;
    const key = scene ? `${scene.kind}:${scene.name}` : 'none';
    if (key === this.sceneKey) return;
    this.sceneKey = key;
    let layer;
    if (!scene) {
      layer = h('div', { class: 'stage-image', style: 'background:#000' });
    } else if (scene.kind === 'color') {
      layer = h('div', { class: 'stage-image', style: `background:${COLORS[scene.name]}` });
    } else {
      layer = h('img', { class: `stage-image ${scene.kind}`, src: stageUrl(scene.kind, scene.name), alt: scene.name });
      layer.addEventListener('error', () => layer.classList.add('missing'));
    }
    const previous = [...this.sceneLayer.children];
    this.sceneLayer.append(layer);
    const reveal = () => {
      layer.classList.add('shown');
      setTimeout(() => previous.forEach(p => p.remove()), 400);
    };
    if (layer.tagName === 'IMG' && !layer.complete) {
      layer.addEventListener('load', reveal, { once: true });
      layer.addEventListener('error', reveal, { once: true });
    } else {
      requestAnimationFrame(reveal);
    }
  }

  renderActors() {
    const seen = new Set();
    this.state.order.forEach((slot, z) => {
      const actor = this.state.actors[slot];
      if (!actor) return;
      seen.add(slot);
      let el = this.actorEls.get(slot);
      if (!el || el.dataset.name !== actor.name) {
        el?.remove();
        el = h('img', { class: 'stage-actor', src: stageUrl('actor', actor.name), alt: actor.name });
        el.dataset.name = actor.name;
        el.style.left = `${(ACTOR_X[actor.pos] ?? 640) - 512}px`;
        el.addEventListener('load', () => el.classList.add('shown'), { once: true });
        this.actorLayer.append(el);
        this.actorEls.set(slot, el);
      }
      el.style.left = `${(ACTOR_X[actor.pos] ?? 640) - 512}px`;
      el.style.zIndex = String(z + 1);
    });
    for (const [slot, el] of this.actorEls) {
      if (!seen.has(slot)) {
        el.classList.remove('shown');
        setTimeout(() => el.remove(), 300);
        this.actorEls.delete(slot);
      }
    }
  }

  renderBgm() {
    const name = this.state.bgm;
    if (name === this.bgmName) return;
    this.bgmName = name;
    if (!name) {
      this.bgm.pause();
      return;
    }
    this.bgm.src = stageUrl('bgm', name);
    this.bgm.volume = this.bgmVolume;
    this.bgm.play().catch(() => {});
  }

  effect(effect) {
    if (effect.type === 'se') {
      const se = new Audio(stageUrl('se', effect.name));
      se.volume = Math.min(1, this.bgmVolume * 1.6 + 0.1);
      se.play().catch(() => {});
    } else if (effect.type === 'quake') {
      this.canvas.classList.remove('quake');
      void this.canvas.offsetWidth;
      this.canvas.style.setProperty('--quake-time', `${effect.duration}ms`);
      this.canvas.classList.add('quake');
    } else if (effect.type === 'flash') {
      this.flash.style.background = effect.color === 'black' ? '#000' : '#fff';
      this.flash.style.transition = 'none';
      this.flash.style.opacity = '1';
      requestAnimationFrame(() => {
        this.flash.style.transition = `opacity ${effect.duration}ms ease-out`;
        this.flash.style.opacity = '0';
      });
    }
  }

  preload(from, count) {
    const state = structuredClone(this.state);
    for (let i = from; i < Math.min(this.messages.length, from + count); i++) {
      for (const command of this.messages[i].commands) {
        applyCommand(state, command, null);
        const a = args(command);
        if (command.name === 'EV' || (command.name === 'BG' && !COLORS[a[0]])) new Image().src = stageUrl(command.name === 'EV' ? 'ev' : 'bg', a[0]);
        if (command.name === 'ACTOR') new Image().src = stageUrl('actor', a[1]);
      }
    }
  }

  scheduleAuto() {
    clearTimeout(this.autoTimer);
    if (!this.auto) return;
    const message = this.messages[this.index];
    const playing = message.voicePath && !this.voice.paused && !this.voice.ended;
    if (playing) return;
    const delay = message.text ? 700 + message.text.length * 60 : 500;
    this.autoTimer = setTimeout(() => this.next(), message.voicePath ? 600 : delay);
  }

  toggleAuto() {
    this.auto = !this.auto;
    this.autoButton.classList.toggle('active', this.auto);
    if (this.auto) this.scheduleAuto();
    else clearTimeout(this.autoTimer);
  }

  toggleUi() {
    this.uiHidden = !this.uiHidden;
    this.element.classList.toggle('ui-hidden', this.uiHidden);
  }

  replayVoice() {
    const message = this.messages[this.index];
    if (!message?.voicePath) return;
    this.voice.currentTime = 0;
    this.voice.play().catch(() => {});
  }

  fullscreen() {
    if (document.fullscreenElement) document.exitFullscreen();
    else this.element.requestFullscreen?.();
  }

  dispose() {
    clearTimeout(this.autoTimer);
    this.voice.pause();
    this.bgm.pause();
    this.spine.dispose();
    this.resizeObserver.disconnect();
    document.removeEventListener('keydown', this.onKey);
  }
}
