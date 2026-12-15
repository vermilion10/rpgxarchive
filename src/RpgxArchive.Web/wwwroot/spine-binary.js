class SkeletonBinary36 {
  constructor(attachmentLoader) {
    this.attachmentLoader = attachmentLoader;
    this.scale = 1;
  }

  readSkeletonData(bytes) {
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.bytes = bytes;
    this.pos = 0;
    this.linkedMeshes = [];
    const scale = this.scale;
    const data = new spine.SkeletonData();
    data.hash = this.string();
    data.version = this.string();
    data.width = this.float();
    data.height = this.float();
    const nonessential = this.bool();
    if (nonessential) {
      data.fps = this.float();
      data.imagesPath = this.string();
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const name = this.string();
      const parent = i === 0 ? null : data.bones[this.varint()];
      const bone = new spine.BoneData(i, name, parent);
      bone.rotation = this.float();
      bone.x = this.float() * scale;
      bone.y = this.float() * scale;
      bone.scaleX = this.float();
      bone.scaleY = this.float();
      bone.shearX = this.float();
      bone.shearY = this.float();
      bone.length = this.float() * scale;
      bone.transformMode = this.varint();
      if (nonessential) this.int();
      data.bones.push(bone);
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const name = this.string();
      const slot = new spine.SlotData(i, name, data.bones[this.varint()]);
      this.rgba(slot.color, this.int());
      const dark = this.int();
      if (dark !== -1) {
        slot.darkColor = new spine.Color(1, 1, 1, 1);
        this.rgb(slot.darkColor, dark);
      }
      slot.attachmentName = this.string();
      slot.blendMode = this.varint();
      data.slots.push(slot);
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const ik = new spine.IkConstraintData(this.string());
      ik.order = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) ik.bones.push(data.bones[this.varint()]);
      ik.target = data.bones[this.varint()];
      ik.mix = this.float();
      ik.bendDirection = this.sbyte();
      data.ikConstraints.push(ik);
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const tc = new spine.TransformConstraintData(this.string());
      tc.order = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) tc.bones.push(data.bones[this.varint()]);
      tc.target = data.bones[this.varint()];
      tc.local = this.bool();
      tc.relative = this.bool();
      tc.offsetRotation = this.float();
      tc.offsetX = this.float() * scale;
      tc.offsetY = this.float() * scale;
      tc.offsetScaleX = this.float();
      tc.offsetScaleY = this.float();
      tc.offsetShearY = this.float();
      tc.rotateMix = this.float();
      tc.translateMix = this.float();
      tc.scaleMix = this.float();
      tc.shearMix = this.float();
      data.transformConstraints.push(tc);
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const pc = new spine.PathConstraintData(this.string());
      pc.order = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) pc.bones.push(data.bones[this.varint()]);
      pc.target = data.slots[this.varint()];
      pc.positionMode = this.varint();
      pc.spacingMode = this.varint();
      pc.rotateMode = this.varint();
      pc.offsetRotation = this.float();
      pc.position = this.float();
      if (pc.positionMode === spine.PositionMode.Fixed) pc.position *= scale;
      pc.spacing = this.float();
      if (pc.spacingMode === spine.SpacingMode.Length || pc.spacingMode === spine.SpacingMode.Fixed) pc.spacing *= scale;
      pc.rotateMix = this.float();
      pc.translateMix = this.float();
      data.pathConstraints.push(pc);
    }

    const defaultSkin = this.skin(data, 'default', nonessential);
    if (defaultSkin) {
      data.defaultSkin = defaultSkin;
      data.skins.push(defaultSkin);
    }
    for (let i = 0, n = this.varint(); i < n; i++) {
      const name = this.string();
      data.skins.push(this.skin(data, name, nonessential));
    }

    for (const linked of this.linkedMeshes) {
      const skin = linked.skin == null ? data.defaultSkin : data.findSkin(linked.skin);
      if (!skin) throw new Error(`Skin not found: ${linked.skin}`);
      const parent = skin.getAttachment(linked.slotIndex, linked.parent);
      if (!parent) throw new Error(`Parent mesh not found: ${linked.parent}`);
      linked.mesh.setParentMesh(parent);
      linked.mesh.updateUVs();
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const event = new spine.EventData(this.string());
      event.intValue = this.varint(false);
      event.floatValue = this.float();
      event.stringValue = this.string();
      data.events.push(event);
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const name = this.string();
      this.animation(name, data);
    }
    return data;
  }

  skin(data, name, nonessential) {
    const slotCount = this.varint();
    if (slotCount === 0) return null;
    const skin = new spine.Skin(name);
    for (let i = 0; i < slotCount; i++) {
      const slotIndex = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) {
        const attachmentName = this.string();
        const attachment = this.attachment(data, skin, slotIndex, attachmentName, nonessential);
        if (attachment) skin.addAttachment(slotIndex, attachmentName, attachment);
      }
    }
    return skin;
  }

  attachment(data, skin, slotIndex, attachmentName, nonessential) {
    const scale = this.scale;
    const name = this.string() ?? attachmentName;
    const type = this.byte();
    switch (type) {
      case 0: {
        const path = this.string() ?? name;
        const rotation = this.float(), x = this.float(), y = this.float();
        const scaleX = this.float(), scaleY = this.float();
        const width = this.float(), height = this.float();
        const color = this.int();
        const region = this.attachmentLoader.newRegionAttachment(skin, name, path);
        if (!region) return null;
        region.path = path;
        region.x = x * scale;
        region.y = y * scale;
        region.scaleX = scaleX;
        region.scaleY = scaleY;
        region.rotation = rotation;
        region.width = width * scale;
        region.height = height * scale;
        this.rgba(region.color, color);
        region.updateOffset();
        return region;
      }
      case 1: {
        const vertexCount = this.varint();
        const vertices = this.vertices(vertexCount);
        if (nonessential) this.int();
        const box = this.attachmentLoader.newBoundingBoxAttachment(skin, name);
        if (!box) return null;
        this.applyVertices(box, vertices, vertexCount);
        return box;
      }
      case 2: {
        const path = this.string() ?? name;
        const color = this.int();
        const vertexCount = this.varint();
        const uvs = this.floats(vertexCount << 1, 1);
        const triangles = this.shorts();
        const vertices = this.vertices(vertexCount);
        const hullLength = this.varint();
        if (nonessential) {
          this.shorts();
          this.float();
          this.float();
        }
        const mesh = this.attachmentLoader.newMeshAttachment(skin, name, path);
        if (!mesh) return null;
        mesh.path = path;
        this.rgba(mesh.color, color);
        this.applyVertices(mesh, vertices, vertexCount);
        mesh.triangles = triangles;
        mesh.regionUVs = uvs;
        mesh.updateUVs();
        mesh.hullLength = hullLength << 1;
        return mesh;
      }
      case 3: {
        const path = this.string() ?? name;
        const color = this.int();
        const skinName = this.string();
        const parent = this.string();
        const inheritDeform = this.bool();
        if (nonessential) {
          this.float();
          this.float();
        }
        const mesh = this.attachmentLoader.newMeshAttachment(skin, name, path);
        if (!mesh) return null;
        mesh.path = path;
        this.rgba(mesh.color, color);
        mesh.inheritDeform = inheritDeform;
        this.linkedMeshes.push({ mesh, skin: skinName, slotIndex, parent });
        return mesh;
      }
      case 4: {
        const closed = this.bool();
        const constantSpeed = this.bool();
        const vertexCount = this.varint();
        const vertices = this.vertices(vertexCount);
        const lengths = spine.Utils.newArray(vertexCount / 3 | 0, 0);
        for (let i = 0; i < lengths.length; i++) lengths[i] = this.float() * scale;
        if (nonessential) this.int();
        const path = this.attachmentLoader.newPathAttachment(skin, name);
        if (!path) return null;
        path.closed = closed;
        path.constantSpeed = constantSpeed;
        this.applyVertices(path, vertices, vertexCount);
        path.lengths = lengths;
        return path;
      }
      case 5: {
        const rotation = this.float(), x = this.float(), y = this.float();
        if (nonessential) this.int();
        const point = this.attachmentLoader.newPointAttachment(skin, name);
        if (!point) return null;
        point.x = x * scale;
        point.y = y * scale;
        point.rotation = rotation;
        return point;
      }
      case 6: {
        const endSlot = this.varint();
        const vertexCount = this.varint();
        const vertices = this.vertices(vertexCount);
        if (nonessential) this.int();
        const clip = this.attachmentLoader.newClippingAttachment(skin, name);
        if (!clip) return null;
        clip.endSlot = data.slots[endSlot];
        this.applyVertices(clip, vertices, vertexCount);
        return clip;
      }
    }
    return null;
  }

  vertices(vertexCount) {
    const length = vertexCount << 1;
    if (!this.bool()) return { vertices: this.floats(length, this.scale), bones: null };
    const weights = [];
    const bones = [];
    for (let i = 0; i < vertexCount; i++) {
      const boneCount = this.varint();
      bones.push(boneCount);
      for (let j = 0; j < boneCount; j++) {
        bones.push(this.varint());
        weights.push(this.float() * this.scale, this.float() * this.scale, this.float());
      }
    }
    return { vertices: spine.Utils.toFloatArray(weights), bones };
  }

  applyVertices(attachment, vertices, vertexCount) {
    attachment.worldVerticesLength = vertexCount << 1;
    attachment.vertices = vertices.vertices;
    attachment.bones = vertices.bones;
  }

  animation(name, data) {
    const scale = this.scale;
    const timelines = [];
    let duration = 0;
    const last = (timeline, entries) => timeline.frames[(timeline.getFrameCount() - 1) * entries];

    for (let i = 0, n = this.varint(); i < n; i++) {
      const slotIndex = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) {
        const type = this.byte();
        const frameCount = this.varint();
        if (type === 0) {
          const timeline = new spine.AttachmentTimeline(frameCount);
          timeline.slotIndex = slotIndex;
          for (let f = 0; f < frameCount; f++) timeline.setFrame(f, this.float(), this.string());
          timelines.push(timeline);
          duration = Math.max(duration, timeline.frames[frameCount - 1]);
        } else if (type === 1) {
          const timeline = new spine.ColorTimeline(frameCount);
          timeline.slotIndex = slotIndex;
          for (let f = 0; f < frameCount; f++) {
            const time = this.float();
            const c = this.int();
            timeline.setFrame(f, time, ((c >>> 24) & 255) / 255, ((c >>> 16) & 255) / 255, ((c >>> 8) & 255) / 255, (c & 255) / 255);
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.ColorTimeline.ENTRIES));
        } else if (type === 2) {
          const timeline = new spine.TwoColorTimeline(frameCount);
          timeline.slotIndex = slotIndex;
          for (let f = 0; f < frameCount; f++) {
            const time = this.float();
            const c = this.int();
            const d = this.int();
            timeline.setFrame(f, time,
              ((c >>> 24) & 255) / 255, ((c >>> 16) & 255) / 255, ((c >>> 8) & 255) / 255, (c & 255) / 255,
              ((d >>> 16) & 255) / 255, ((d >>> 8) & 255) / 255, (d & 255) / 255);
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.TwoColorTimeline.ENTRIES));
        }
      }
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const boneIndex = this.varint();
      for (let j = 0, m = this.varint(); j < m; j++) {
        const type = this.byte();
        const frameCount = this.varint();
        if (type === 0) {
          const timeline = new spine.RotateTimeline(frameCount);
          timeline.boneIndex = boneIndex;
          for (let f = 0; f < frameCount; f++) {
            timeline.setFrame(f, this.float(), this.float());
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.RotateTimeline.ENTRIES));
        } else if (type >= 1 && type <= 3) {
          const timeline = type === 2 ? new spine.ScaleTimeline(frameCount)
            : type === 3 ? new spine.ShearTimeline(frameCount) : new spine.TranslateTimeline(frameCount);
          const timelineScale = type === 1 ? scale : 1;
          timeline.boneIndex = boneIndex;
          for (let f = 0; f < frameCount; f++) {
            timeline.setFrame(f, this.float(), this.float() * timelineScale, this.float() * timelineScale);
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.TranslateTimeline.ENTRIES));
        }
      }
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const index = this.varint();
      const frameCount = this.varint();
      const timeline = new spine.IkConstraintTimeline(frameCount);
      timeline.ikConstraintIndex = index;
      for (let f = 0; f < frameCount; f++) {
        timeline.setFrame(f, this.float(), this.float(), this.sbyte());
        if (f < frameCount - 1) this.curve(f, timeline);
      }
      timelines.push(timeline);
      duration = Math.max(duration, last(timeline, spine.IkConstraintTimeline.ENTRIES));
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const index = this.varint();
      const frameCount = this.varint();
      const timeline = new spine.TransformConstraintTimeline(frameCount);
      timeline.transformConstraintIndex = index;
      for (let f = 0; f < frameCount; f++) {
        timeline.setFrame(f, this.float(), this.float(), this.float(), this.float(), this.float());
        if (f < frameCount - 1) this.curve(f, timeline);
      }
      timelines.push(timeline);
      duration = Math.max(duration, last(timeline, spine.TransformConstraintTimeline.ENTRIES));
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const index = this.varint();
      const constraint = data.pathConstraints[index];
      for (let j = 0, m = this.varint(); j < m; j++) {
        const type = this.sbyte();
        const frameCount = this.varint();
        if (type === 0 || type === 1) {
          let timelineScale = 1;
          let timeline;
          if (type === 1) {
            timeline = new spine.PathConstraintSpacingTimeline(frameCount);
            if (constraint.spacingMode === spine.SpacingMode.Length || constraint.spacingMode === spine.SpacingMode.Fixed) timelineScale = scale;
          } else {
            timeline = new spine.PathConstraintPositionTimeline(frameCount);
            if (constraint.positionMode === spine.PositionMode.Fixed) timelineScale = scale;
          }
          timeline.pathConstraintIndex = index;
          for (let f = 0; f < frameCount; f++) {
            timeline.setFrame(f, this.float(), this.float() * timelineScale);
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.PathConstraintPositionTimeline.ENTRIES));
        } else if (type === 2) {
          const timeline = new spine.PathConstraintMixTimeline(frameCount);
          timeline.pathConstraintIndex = index;
          for (let f = 0; f < frameCount; f++) {
            timeline.setFrame(f, this.float(), this.float(), this.float());
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, last(timeline, spine.PathConstraintMixTimeline.ENTRIES));
        }
      }
    }

    for (let i = 0, n = this.varint(); i < n; i++) {
      const skin = data.skins[this.varint()];
      for (let j = 0, m = this.varint(); j < m; j++) {
        const slotIndex = this.varint();
        for (let k = 0, o = this.varint(); k < o; k++) {
          const attachment = skin.getAttachment(slotIndex, this.string());
          const weighted = attachment.bones != null;
          const vertices = attachment.vertices;
          const deformLength = weighted ? vertices.length / 3 * 2 : vertices.length;
          const frameCount = this.varint();
          const timeline = new spine.DeformTimeline(frameCount);
          timeline.slotIndex = slotIndex;
          timeline.attachment = attachment;
          for (let f = 0; f < frameCount; f++) {
            const time = this.float();
            let deform;
            let end = this.varint();
            if (end === 0) {
              deform = weighted ? spine.Utils.newFloatArray(deformLength) : vertices;
            } else {
              deform = spine.Utils.newFloatArray(deformLength);
              const start = this.varint();
              end += start;
              for (let v = start; v < end; v++) deform[v] = this.float() * scale;
              if (!weighted) for (let v = 0; v < deform.length; v++) deform[v] += vertices[v];
            }
            timeline.setFrame(f, time, deform);
            if (f < frameCount - 1) this.curve(f, timeline);
          }
          timelines.push(timeline);
          duration = Math.max(duration, timeline.frames[frameCount - 1]);
        }
      }
    }

    const drawOrderCount = this.varint();
    if (drawOrderCount > 0) {
      const timeline = new spine.DrawOrderTimeline(drawOrderCount);
      const slotCount = data.slots.length;
      for (let i = 0; i < drawOrderCount; i++) {
        const time = this.float();
        const offsetCount = this.varint();
        const drawOrder = spine.Utils.newArray(slotCount, -1);
        const unchanged = spine.Utils.newArray(slotCount - offsetCount, 0);
        let originalIndex = 0, unchangedIndex = 0;
        for (let j = 0; j < offsetCount; j++) {
          const slotIndex = this.varint();
          while (originalIndex !== slotIndex) unchanged[unchangedIndex++] = originalIndex++;
          drawOrder[originalIndex + this.varint()] = originalIndex++;
        }
        while (originalIndex < slotCount) unchanged[unchangedIndex++] = originalIndex++;
        for (let j = slotCount - 1; j >= 0; j--) if (drawOrder[j] === -1) drawOrder[j] = unchanged[--unchangedIndex];
        timeline.setFrame(i, time, drawOrder);
      }
      timelines.push(timeline);
      duration = Math.max(duration, timeline.frames[drawOrderCount - 1]);
    }

    const eventCount = this.varint();
    if (eventCount > 0) {
      const timeline = new spine.EventTimeline(eventCount);
      for (let i = 0; i < eventCount; i++) {
        const time = this.float();
        const eventData = data.events[this.varint()];
        const event = new spine.Event(time, eventData);
        event.intValue = this.varint(false);
        event.floatValue = this.float();
        event.stringValue = this.bool() ? this.string() : eventData.stringValue;
        timeline.setFrame(i, event);
      }
      timelines.push(timeline);
      duration = Math.max(duration, timeline.frames[eventCount - 1]);
    }

    data.animations.push(new spine.Animation(name, timelines, duration));
  }

  curve(frameIndex, timeline) {
    const type = this.byte();
    if (type === 1) timeline.setStepped(frameIndex);
    else if (type === 2) timeline.setCurve(frameIndex, this.float(), this.float(), this.float(), this.float());
  }

  rgba(color, value) {
    color.set(((value >>> 24) & 255) / 255, ((value >>> 16) & 255) / 255, ((value >>> 8) & 255) / 255, (value & 255) / 255);
  }

  rgb(color, value) {
    color.set(((value >>> 16) & 255) / 255, ((value >>> 8) & 255) / 255, (value & 255) / 255, 1);
  }

  byte() {
    return this.bytes[this.pos++];
  }

  sbyte() {
    return this.view.getInt8(this.pos++);
  }

  bool() {
    return this.byte() !== 0;
  }

  int() {
    const value = this.view.getInt32(this.pos);
    this.pos += 4;
    return value;
  }

  float() {
    const value = this.view.getFloat32(this.pos);
    this.pos += 4;
    return value;
  }

  varint(optimizePositive = true) {
    let b = this.byte();
    let result = b & 0x7f;
    if (b & 0x80) {
      b = this.byte();
      result |= (b & 0x7f) << 7;
      if (b & 0x80) {
        b = this.byte();
        result |= (b & 0x7f) << 14;
        if (b & 0x80) {
          b = this.byte();
          result |= (b & 0x7f) << 21;
          if (b & 0x80) result |= (this.byte() & 0x7f) << 28;
        }
      }
    }
    return optimizePositive ? result : ((result >>> 1) ^ -(result & 1));
  }

  string() {
    const count = this.varint();
    if (count === 0) return null;
    if (count === 1) return '';
    const text = new TextDecoder().decode(this.bytes.subarray(this.pos, this.pos + count - 1));
    this.pos += count - 1;
    return text;
  }

  floats(n, scale) {
    const array = spine.Utils.newFloatArray(n);
    for (let i = 0; i < n; i++) array[i] = this.float() * scale;
    return array;
  }

  shorts() {
    const n = this.varint();
    const array = new Array(n);
    for (let i = 0; i < n; i++) {
      array[i] = (this.bytes[this.pos] << 8) | this.bytes[this.pos + 1];
      this.pos += 2;
    }
    return array;
  }
}
