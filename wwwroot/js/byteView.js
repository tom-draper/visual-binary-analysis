const PREFIXES = ["hex", "text", "byte"];

// Highlights the hovered byte in all three views. Kept out of .NET so that
// moving the mouse costs no interop calls.
export function initializeByteView(container) {
  const controller = new AbortController();
  const options = { signal: controller.signal };
  let active = [];

  function setActive(index) {
    active.forEach((element) => element.classList.remove("active"));
    active = index === undefined
      ? []
      : PREFIXES.map((prefix) => document.getElementById(`${prefix}-${index}`)).filter(Boolean);
    active.forEach((element) => element.classList.add("active"));
  }

  container.addEventListener("mouseover", (e) => {
    setActive(/^(?:hex|text|byte)-(\d+)$/.exec(e.target.id)?.[1]);
  }, options);
  container.addEventListener("mouseleave", () => setActive(undefined), options);

  return {
    scrollTo: (index) => document.getElementById(`text-${index}`)?.scrollIntoView({ block: "nearest", behavior: "instant" }),
    dispose: () => controller.abort(),
  };
}
