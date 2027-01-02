// Stickers can be dragged anywhere on the page, or moved with the arrow keys.
(() => {
  const stickers = [...document.querySelectorAll(".sticker")];
  const reset = document.getElementById("reset-stickers");

  const place = (sticker, x, y) => {
    sticker.at = [x, y];
    sticker.style.setProperty("--x", `${x}px`);
    sticker.style.setProperty("--y", `${y}px`);
    if (reset) reset.hidden = !stickers.some((s) => s.at && (s.at[0] || s.at[1]));
  };
  const peel = (sticker, art, event) => {
    if (!art.naturalWidth || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const width = sticker.offsetWidth, height = sticker.offsetHeight;
    const gripX = event.offsetX - width / 2, gripY = event.offsetY - height / 2;
    const turn = parseFloat(getComputedStyle(sticker).getPropertyValue("--turn")) * Math.PI / 180;
    const resolution = Math.min(3, Math.max(2, devicePixelRatio));
    const size = Math.ceil(Math.hypot(width, height) * resolution / 2) * 2;
    const surface = document.createElement("canvas");
    surface.width = surface.height = size;
    surface.style.width = surface.style.height = size / resolution + "px";
    const source = surface.cloneNode(), lifted = surface.cloneNode();
    const paper = source.getContext("2d"), view = surface.getContext("2d");
    const fold = lifted.getContext("2d");
    if (!paper || !view || !fold) return;

    const edge = Math.min(1, Math.hypot(gripX / width, gripY / height) * 2);
    const reach = Math.min(width, height);
    const center = size / 2;
    let angle, grip, far, near, travel, bend;
    let progress = 0, target = 0, frame, last;
    let detached = false, released = false, free = 0;
    let destinationX, destinationY;
    const [originX, originY] = sticker.at || [0, 0];

    const begin = (dx, dy) => {
      const direction = Math.atan2(-dy, -dx) - turn;
      const radial = Math.atan2(gripY / height, gripX / width);
      const delta = Math.atan2(Math.sin(direction - radial), Math.cos(direction - radial));
      angle = radial + delta * (1 - .88 * edge);
      const cos = Math.cos(angle), sin = Math.sin(angle);
      const extent = (width * Math.abs(cos) + height * Math.abs(sin)) * resolution / 2;
      grip = center + (gripX * cos + gripY * sin) * resolution;
      far = Math.round(center - extent);
      near = Math.min(center + extent, grip + reach * resolution * .09);
      bend = 1.24 + .94 * Math.max(0, Math.cos(direction - angle));
      travel = Math.max(30, (grip - far) / resolution * (1 - Math.sin(bend) / bend), reach * .35);
      surface.style.transform = "translate(-50%, -50%) rotate(" + angle + "rad)";
      sticker.append(surface);
    };

    const draw = () => {
      if (!progress) {
        view.clearRect(0, 0, size, size);
        sticker.classList.remove("is-curled");
        return;
      }
      const crease = Math.round(near - progress * (near - far));
      const span = Math.max(2, grip - crease, reach * resolution * .14);
      const peak = (bend * (1 - free) + .55 * free) * Math.min(1, progress * 5);
      const radius = peak ? span / (2 * peak) : 0;
      const arc = span / 2;
      const project = (x) => {
        const d = x - crease;
        if (d <= 0 || !peak) return x;
        if (d <= arc) return crease + radius * Math.sin(d / radius);
        const end = crease + 2 * radius * Math.sin(peak);
        if (d < span) return end - radius * Math.sin((span - d) / radius);
        return end + d - span;
      };

      paper.clearRect(0, 0, size, size);
      paper.save();
      paper.translate(center, center);
      paper.rotate(-angle);
      paper.scale(resolution, resolution);
      paper.drawImage(art, -width / 2, -height / 2, width, height);
      paper.restore();
      const shade = paper.createLinearGradient(crease, 0, crease + span, 0);
      for (let i = 0; i <= 64; i++) {
        const t = i / 64;
        const tilt = peak * (1 - Math.abs(2 * t - 1));
        const light = Math.sin(tilt);
        let colour = "rgba(255,255,255," + .46 * light + ")";
        if (tilt > Math.PI / 2) colour = "rgb(240,237,228)";
        else if (t > .5) colour = "rgba(25,18,44," + .29 * light + ")";
        shade.addColorStop(t, colour);
      }
      paper.globalCompositeOperation = "source-atop";
      paper.fillStyle = shade;
      paper.fillRect(crease, 0, span, size);
      paper.globalCompositeOperation = "source-over";

      view.clearRect(0, 0, size, size);
      if (crease > 0) view.drawImage(source, 0, 0, crease, size, 0, 0, crease, size);
      fold.clearRect(0, 0, size, size);
      let previous = crease;
      for (let x = crease; x < size; x++) {
        const next = Math.round(project(x + 1));
        if (next !== previous) fold.drawImage(source, x, 0, 1, size, Math.min(next, previous), 0, 1, size);
        previous = next;
      }
      const shadow = resolution * progress * (1 - free);
      view.save();
      view.shadowColor = shadow ? "rgba(22,16,36,.36)" : "transparent";
      view.shadowBlur = 7 * shadow;
      view.shadowOffsetX = 9 * shadow;
      view.shadowOffsetY = 3 * shadow;
      view.drawImage(lifted, 0, 0);
      view.restore();
      const compression = (grip - far) * (1 - Math.sin(bend) / bend);
      const ease = free * free * (3 - 2 * free);
      const pin = detached ? progress * (grip - project(grip) - compression * (1 - ease)) / resolution : 0;
      sticker.classList.add("is-curled");
      surface.style.transform = "translate(-50%, -50%) rotate(" + angle + "rad) translateX(" + pin + "px)";
      const elevation = free * progress;
      surface.style.filter = elevation ? "drop-shadow(0 " + elevation * 9 + "px " + elevation * 6 + "px rgba(20,15,50,.28))" : "none";
    };

    const clear = () => {
      cancelAnimationFrame(frame);
      surface.remove();
      sticker.classList.remove("is-curled");
      sticker.curl = null;
    };
    const animate = (now) => {
      const elapsed = Math.min(34, Math.max(0, now - last));
      last = now;
      if (detached && free < 1) {
        free = Math.min(1, free + elapsed / 165);
        const ease = free * free * (3 - 2 * free);
        place(sticker, originX + (destinationX - originX) * ease, originY + (destinationY - originY) * ease);
      } else {
        const step = elapsed / (released && !target ? 265 : 145);
        progress += Math.max(-step, Math.min(step, target - progress));
        if (progress === 1) detached = true;
        if (!progress && released) return clear();
      }
      draw();
      if (released && free === 1) target = 0;
      frame = progress !== target || (detached && free < 1) ? requestAnimationFrame(animate) : null;
    };
    const resume = () => {
      if (frame == null) {
        last = performance.now();
        frame = requestAnimationFrame(animate);
      }
    };
    return {
      clear,
      move(dx, dy, x, y) {
        const distance = Math.hypot(dx, dy);
        if (angle === undefined) {
          if (distance < 4) return;
          begin(dx, dy);
        }
        destinationX = x;
        destinationY = y;
        if (free === 1) place(sticker, x, y);
        else if (!detached) target = Math.min(1, distance / travel);
        if (free < 1 && progress !== target) resume();
      },
      release() {
        if (angle === undefined) return clear();
        released = true;
        if (target < 1 || free === 1) target = 0;
        resume();
      },
    };
  };

  stickers.forEach((sticker) => {
    const art = sticker.querySelector("img");
    const gloss = () => {
      sticker.style.setProperty("--art", `url("${art.src}")`);
      sticker.classList.add("has-art");
    };
    if (art.complete && art.naturalWidth) gloss(); else art.addEventListener("load", gloss, { once: true });

    let grab = null;
    sticker.addEventListener("pointerdown", (event) => {
      if (grab || !event.isPrimary || event.button !== 0) return;
      const [x, y] = sticker.at || [0, 0];
      const box = sticker.getBoundingClientRect();
      const left = box.left + scrollX, top = box.top + scrollY;
      grab = {
        id: event.pointerId, startX: event.pageX, startY: event.pageY,
        x: x - event.pageX, y: y - event.pageY,
        minX: x - left, maxX: x + document.documentElement.clientWidth - left - box.width,
        minY: y - top, maxY: y + document.documentElement.scrollHeight - top - box.height,
      };
      grab.threshold = Math.max(30, Math.min(box.width, box.height) * .35);
      sticker.setPointerCapture(event.pointerId);
      sticker.curl?.clear();
      sticker.curl = peel(sticker, art, event);
      sticker.classList.add("is-held");
    });
    sticker.addEventListener("pointermove", (event) => {
      if (event.pointerId !== grab?.id) return;
      const x = Math.min(Math.max(grab.x + event.pageX, grab.minX), grab.maxX);
      const y = Math.min(Math.max(grab.y + event.pageY, grab.minY), grab.maxY);
      const dx = event.pageX - grab.startX, dy = event.pageY - grab.startY;
      if (sticker.curl) sticker.curl.move(dx, dy, x, y);
      else if (Math.hypot(dx, dy) >= grab.threshold) {
        grab.threshold = 0;
        place(sticker, x, y);
      }
    });
    const drop = (event) => {
      if (event.pointerId !== grab?.id) return;
      grab = null;
      sticker.classList.remove("is-held");
      sticker.curl?.release();
    };
    sticker.addEventListener("lostpointercapture", drop);
    sticker.addEventListener("pointerup", drop);
    sticker.addEventListener("pointercancel", drop);

    sticker.addEventListener("keydown", (event) => {
      if (grab) return;
      const step = event.shiftKey ? 2 : 14;
      const move = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[event.key];
      if (!move) return;
      event.preventDefault();
      sticker.curl?.clear();
      const [x, y] = sticker.at || [0, 0];
      place(sticker, x + move[0], y + move[1]);
    });
  });

  reset?.addEventListener("click", () => stickers.forEach((sticker) => { sticker.curl?.clear(); place(sticker, 0, 0); }));
})();
