import { onBeforeUnmount, onMounted, ref } from 'vue';

const MOBILE_BREAKPOINT = 768;

export function useMobileViewport() {
  const isMobileViewport = ref(false);

  const updateViewport = () => {
    isMobileViewport.value = window.innerWidth <= MOBILE_BREAKPOINT;
    const height = window.visualViewport?.height || window.innerHeight;
    document.documentElement.style.setProperty('--app-viewport-height', `${Math.round(height)}px`);
  };

  onMounted(() => {
    updateViewport();
    window.addEventListener('resize', updateViewport, { passive: true });
    window.addEventListener('orientationchange', updateViewport, { passive: true });
    window.visualViewport?.addEventListener('resize', updateViewport, { passive: true });
    window.visualViewport?.addEventListener('scroll', updateViewport, { passive: true });
  });

  onBeforeUnmount(() => {
    window.removeEventListener('resize', updateViewport);
    window.removeEventListener('orientationchange', updateViewport);
    window.visualViewport?.removeEventListener('resize', updateViewport);
    window.visualViewport?.removeEventListener('scroll', updateViewport);
    document.documentElement.style.removeProperty('--app-viewport-height');
  });

  return { isMobileViewport, updateViewport };
}
