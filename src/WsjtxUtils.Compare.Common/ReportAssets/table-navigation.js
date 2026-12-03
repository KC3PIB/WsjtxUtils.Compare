// Keep arrow-key scrolling on the focused table region and preserve native shortcuts elsewhere.
document.addEventListener("keydown", (event) => {
    if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    const region = event.target;
    if (!(region instanceof HTMLElement) || !region.classList.contains("table-wrap")) return;
    const direction = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
    if (!direction || region.scrollWidth <= region.clientWidth) return;
    const before = region.scrollLeft;
    region.scrollLeft += direction * Math.max(24, region.clientWidth / 8);
    if (region.scrollLeft !== before) event.preventDefault();
});
