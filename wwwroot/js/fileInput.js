// Handled here rather than in .NET because dragover fires continuously.
export function initializeFileInput(dropZone, inputFile) {
  const controller = new AbortController();
  const options = { signal: controller.signal };
  const setHover = (hover) => dropZone.classList.toggle("hover", hover);

  dropZone.addEventListener("dragover", () => setHover(true), options);
  dropZone.addEventListener("dragleave", (e) => {
    if (!dropZone.contains(e.relatedTarget)) setHover(false);
  }, options);
  dropZone.addEventListener("drop", () => setHover(false), options);

  // Listens on the document so a paste works without focusing the file input.
  document.addEventListener("paste", (e) => {
    if (!e.clipboardData?.files.length) return;
    e.preventDefault();
    inputFile.files = e.clipboardData.files;
    inputFile.dispatchEvent(new Event("change", { bubbles: true }));
  }, options);

  return {
    read: async (offset, length) =>
      new Uint8Array(await inputFile.files[0].slice(offset, offset + length).arrayBuffer()),
    dispose: () => controller.abort(),
  };
}
