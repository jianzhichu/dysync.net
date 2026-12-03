import { ref, nextTick, onMounted, onActivated, onDeactivated, onBeforeUnmount } from 'vue';

// Size a page inside the console using the real tab bar/footer and padding,
// rather than assuming a fixed number of pixels can be subtracted from 100vh.
export function useAvailablePageHeight() {
  const pageElement = ref<HTMLElement>();
  const availableHeight = ref<number>();
  let observer: ResizeObserver | undefined;
  let frame = 0;

  function measure() {
    const page = pageElement.value;
    const viewport = page?.closest<HTMLElement>('.stepin-view-main');
    if (!page || !viewport || page.getClientRects().length === 0) return;
    let bottom = viewport.getBoundingClientRect().bottom;
    let bottomSpacing = 0;
    let scrollOffset = 0;
    for (let parent = page.parentElement; parent; parent = parent.parentElement) {
      const style = getComputedStyle(parent);
      bottomSpacing += (parseFloat(style.paddingBottom) || 0) + (parseFloat(style.borderBottomWidth) || 0);
      scrollOffset += parent.scrollTop;
      if (parent.classList.contains('stepin-tabs-view-content') && ['auto', 'scroll'].includes(style.overflowY))
        bottom = Math.min(bottom, parent.getBoundingClientRect().bottom);
      if (parent === viewport) break;
    }
    availableHeight.value = Math.max(0, Math.floor(bottom - page.getBoundingClientRect().top - scrollOffset - bottomSpacing));
  }
  function scheduleMeasure() {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(measure);
  }
  async function observe() {
    await nextTick();
    observer?.disconnect();
    const viewport = pageElement.value?.closest('.stepin-view-main');
    if (!viewport) return;
    observer = new ResizeObserver(scheduleMeasure);
    observer.observe(viewport);
    const tabs = viewport.querySelector('.stepin-tabs-view-head');
    if (tabs) observer.observe(tabs);
    scheduleMeasure();
  }
  function stop() { observer?.disconnect(); cancelAnimationFrame(frame); }
  onMounted(observe);
  onActivated(observe);
  onDeactivated(stop);
  onBeforeUnmount(stop);
  return { pageElement, availableHeight };
}
