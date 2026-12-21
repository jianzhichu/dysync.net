import { computed, watchEffect } from 'vue';
import { usePreferredDark, useStorage } from '@vueuse/core';

export const skin = useStorage<'classic' | 'aurora'>('dysync-skin', 'classic');
export const mode = useStorage<'day' | 'night' | 'auto'>('theme-mode', 'day');
const preferredDark = usePreferredDark();
export const dark = computed(() => mode.value === 'auto' ? preferredDark.value : mode.value === 'night');
export const aurora = computed(() => skin.value === 'aurora');
export const appearanceColors = computed(() => ({
  middle: { 'bg-base': dark.value ? (aurora.value ? '#151929' : '#1a1a2e') : '#ffffff' },
  primary: { DEFAULT: aurora.value ? (dark.value ? '#938aff' : '#5046ff') : '#722ed1' },
}));

watchEffect(() => {
  const root = document.documentElement;
  root.classList.toggle('dark-mode', dark.value);
  root.classList.toggle('aurora', aurora.value);
});
