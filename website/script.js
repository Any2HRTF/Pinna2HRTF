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
  const stick = (sticker) => {
    sticker.classList.remove("is-held", "is-stuck");
    void sticker.offsetWidth;
    sticker.classList.add("is-stuck");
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
      if (!event.isPrimary || event.button !== 0) return;
      const [x, y] = sticker.at || [0, 0];
      const box = sticker.getBoundingClientRect();
      const left = box.left + scrollX, top = box.top + scrollY;
      grab = {
        x: x - event.pageX, y: y - event.pageY,
        minX: x - left, maxX: x + document.documentElement.clientWidth - left - box.width,
        minY: y - top, maxY: y + document.documentElement.scrollHeight - top - box.height,
      };
      sticker.setPointerCapture(event.pointerId);
      sticker.classList.remove("is-stuck");
      sticker.classList.add("is-held");
    });
    sticker.addEventListener("pointermove", (event) => {
      if (!grab) return;
      place(sticker,
        Math.min(Math.max(grab.x + event.pageX, grab.minX), grab.maxX),
        Math.min(Math.max(grab.y + event.pageY, grab.minY), grab.maxY));
    });
    const drop = () => { if (grab) { grab = null; stick(sticker); } };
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

  reset?.addEventListener("click", () => stickers.forEach((sticker) => { place(sticker, 0, 0); stick(sticker); }));
})();
