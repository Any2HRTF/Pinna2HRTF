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
    const source = surface.cloneNode();
    const paper = source.getContext("2d"), view = surface.getContext("2d");
    if (!paper || !view) return;

    const edge = Math.min(1, Math.hypot(gripX / width, gripY / height) * 2);
    const reach = Math.min(width, height);
    const initialAngle = Math.atan2(gripY / height, gripX / width);
    let angle = initialAngle;
    let pull = 0, distance = 0, lift = 0, frame;
    let target = .34 * edge, releaseTime, releaseLift;
    const draw = () => {
      const cos = Math.cos(angle), sin = Math.sin(angle);
      const grip = (gripX * cos + gripY * sin) * resolution;
      const end = (width * Math.abs(cos) + height * Math.abs(sin)) * resolution / 2;
      const depth = Math.min(end * 1.16, end - grip + resolution * reach * (.08 + .1 * pull));
      const crease = Math.round(size / 2 + end - depth * lift);
      const radius = reach * resolution * .095;
      const bend = lift * (1.14 + 1.32 * pull) * (.64 + .36 * edge);
      const arc = radius * bend;
      const project = (x) => {
        const d = Math.max(0, x - crease);
        return x - d + radius * Math.sin(Math.min(d / radius, bend)) + Math.max(0, d - arc) * Math.cos(bend);
      };

      paper.clearRect(0, 0, size, size);
      paper.save();
      paper.translate(size / 2, size / 2);
      paper.rotate(-angle);
      paper.scale(resolution, resolution);
      paper.drawImage(art, -width / 2, -height / 2, width, height);
      paper.restore();
      const shade = paper.createLinearGradient(crease, 0, crease + radius * Math.PI, 0);
      shade.addColorStop(0, "rgba(25,20,45,0)");
      shade.addColorStop(.21, "rgba(255,255,255,.36)");
      shade.addColorStop(.49, "rgba(35,28,55,.48)");
      shade.addColorStop(.5, "#a9a6b0");
      shade.addColorStop(.68, "#fcfaf2");
      shade.addColorStop(1, "#e1ded9");
      paper.globalCompositeOperation = "source-atop";
      paper.fillStyle = shade;
      paper.fillRect(crease, 0, arc, size);
      paper.fillStyle = bend > Math.PI / 2 ? "#f2efe7" : "rgba(255,255,255,.12)";
      paper.globalAlpha = Math.min(1, bend * 2);
      paper.fillRect(crease + arc, 0, size, size);
      paper.globalAlpha = 1;
      paper.globalCompositeOperation = "source-over";

      view.clearRect(0, 0, size, size);
      view.drawImage(source, 0, 0, crease, size, 0, 0, crease, size);
      let previous = crease;
      for (let x = crease; x < size; x++) {
        const next = Math.round(project(x + 1));
        if (next !== previous) view.drawImage(source, x, 0, 1, size, Math.min(next, previous), 0, 1, size);
        previous = next;
      }
      const pin = (size / 2 + grip - project(size / 2 + grip)) / resolution;
      surface.style.transform = "translate(-50%, -50%) rotate(" + angle + "rad) translateX(" + pin + "px)";
      surface.style.filter = "drop-shadow(0 " + (lift * 8) + "px " + (lift * 5) + "px rgba(20,15,50,.28))";
    };

    const clear = () => {
      cancelAnimationFrame(frame);
      surface.remove();
      sticker.classList.remove("is-curled");
      sticker.curl = null;
    };
    let last = performance.now();
    const animate = (now) => {
      const elapsed = Math.max(0, now - last);
      last = now;
      if (releaseTime !== undefined) {
        const progress = Math.max(0, now - releaseTime) / 300;
        if (progress >= 1 || !releaseLift) return clear();
        lift = releaseLift * (1 + Math.cos(Math.PI * progress)) / 2;
      } else {
        lift += (target - lift) * (1 - Math.exp(-elapsed / 45));
        if (Math.abs(target - lift) < .006) lift = target;
      }
      draw();
      frame = releaseTime === undefined && lift === target ? null : requestAnimationFrame(animate);
    };
    const resume = () => {
      if (frame == null) {
        last = performance.now();
        frame = requestAnimationFrame(animate);
      }
    };
    draw();
    sticker.append(surface);
    sticker.classList.add("is-curled");
    resume();
    return {
      clear,
      move(dx, dy) {
        const length = Math.hypot(dx, dy);
        if (length < 1 || distance >= reach * .28) return;
        distance = Math.max(length, distance);
        const direction = Math.atan2(-dy, -dx) - turn;
        const weight = 1 - Math.min(1, edge * 1.4) * .86;
        const delta = Math.atan2(Math.sin(direction - initialAngle), Math.cos(direction - initialAngle));
        angle = initialAngle + delta * weight;
        pull = Math.max(0, Math.cos(direction - angle));
        target = Math.min(1, .34 * edge + distance / (reach * .28));
        resume();
      },
      release() {
        releaseTime = performance.now();
        releaseLift = lift;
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
      sticker.setPointerCapture(event.pointerId);
      sticker.curl?.clear();
      sticker.curl = peel(sticker, art, event);
      sticker.classList.add("is-held");
    });
    sticker.addEventListener("pointermove", (event) => {
      if (event.pointerId !== grab?.id) return;
      sticker.curl?.move(event.pageX - grab.startX, event.pageY - grab.startY);
      place(sticker,
        Math.min(Math.max(grab.x + event.pageX, grab.minX), grab.maxX),
        Math.min(Math.max(grab.y + event.pageY, grab.minY), grab.maxY));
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
      const step = event.shiftKey ? 2 : 14;
      const move = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[event.key];
      if (!move) return;
      event.preventDefault();
      const [x, y] = sticker.at || [0, 0];
      place(sticker, x + move[0], y + move[1]);
    });
  });

  reset?.addEventListener("click", () => stickers.forEach((sticker) => { sticker.curl?.clear(); place(sticker, 0, 0); }));
})();
