(() => {
  const select = document.querySelector(".docs-version select");
  const current = select.selectedIndex;
  select.addEventListener("change", () => { location.href = select.value + location.hash; });
  window.addEventListener("pageshow", () => { select.selectedIndex = current; });
})();
